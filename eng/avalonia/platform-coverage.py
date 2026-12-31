"""Join per-case Coverlet counters with the parity inventory and successful VSTest results."""

# parity-scaffolding: a suite-wide line hit alone cannot identify the passing test that exercised a route.
import argparse
import hashlib
from collections import defaultdict
import json
from pathlib import Path
import xml.etree.ElementTree as ET


def load(path):
    with path.open(encoding="utf-8-sig") as stream:
        return json.load(stream)


def source_path(name):
    _, sep, suffix = name.replace("\\", "/").rpartition("/src/")
    return "src/" + suffix if sep else None


def passing_tests(trx):
    """Never let another case with the same name mask a skip or failure."""
    root = ET.parse(trx)
    methods = {}
    for test in root.iterfind(".//{*}UnitTest"):
        method = test.find("{*}TestMethod")
        methods[test.get("id")] = method.get("className") + "." + method.get("name")
    outcomes = defaultdict(set)
    for result in root.iterfind(".//{*}UnitTestResult"):
        outcomes[methods[result.get("testId")]].add(result.get("outcome"))
    return {name for name, states in outcomes.items() if states == {"Passed"}}


def read_branch_review(path, tree):
    """Use reviewed call targets only where both builds have the same straight-line branch."""
    review = load(path)
    if review["tree"] != tree:
        raise ValueError("Branch review does not match the instrumented tree")
    programs = []
    for system in ("windows", "linux"):
        artifact = review[system]
        data = Path(artifact["path"]).read_bytes()
        if hashlib.sha256(data).hexdigest() != artifact["sha256"]:
            raise ValueError("Changed disassembly")
        programs.append([json.loads(line) for line in data.splitlines()])
    if not programs[0] or programs[0] != programs[1]:
        raise ValueError("Desktop instruction streams disagree")

    # The exporter records a single source sequence point and its full instruction list per record.
    sites = {}
    for call in review["calls"]:
        source = call["path"]
        position = call["line"], call["column"]
        key = (source, *position)
        if key in sites or not source.startswith("src/") or ".." in Path(source).parts:
            raise ValueError(f"Invalid or duplicate branch site {key}")
        points = [p for p in programs[0]
                  if p["path"] == source and p["module"] == call["module"] and p["method"] == call["method"]
                  and (p["StartLine"], p["StartColumn"]) <= position < (p["EndLine"], p["EndColumn"])]
        if len(points) != 1 or points[0]["StartLine"] != call["start"]:
            raise ValueError(f"Ambiguous sequence point {key}")
        point = points[0]
        if hashlib.sha256(Path(source).read_bytes()).hexdigest() != point["hash"].lower():
            raise ValueError(f"Source differs from the portable symbols at {key}")
        code = point["code"]
        offsets = [op["Offset"] for op in code]
        branch = offsets.index(call["offset"])
        entry = offsets.index(call["endOffset"])
        target = offsets.index(call["operation"])
        if (not branch < entry <= target
                or code[branch]["flow"] != "Cond_Branch" or code[branch]["target"] < 0
                or (entry != branch + 1 and code[branch]["target"] != call["endOffset"])
                or any(op["flow"] not in ("Call", "Next") for op in code[entry:target])
                or code[target]["op"] not in ("call", "callvirt", "newobj", "ldsfld")
                or code[target]["operand"] != call["operand"]):
            raise ValueError(f"Branch does not establish the reviewed call at {key}")
        sites[key] = call
    return sites


def read_map(path, edges=None, edge_counters=None):
    """Coverlet numbers counters within each assembly. Branch counters never count as line hits."""
    identifier = None
    modules = {}
    for _, node in ET.iterparse(path):
        tag = node.tag.split("}")[-1]
        if tag == "Identifier":
            identifier = node.text
        elif tag in ("Lines", "Branches", "BranchesInCompiledGeneratedClass"):
            node.clear()
        elif tag == "InstrumenterResult":
            documents = {
                int(pair.findtext("{*}Value/{*}Index")): source_path(pair.findtext("{*}Key"))
                for pair in node.find("{*}Documents")
            }
            module = node.findtext("{*}Module")
            counters = []
            for item in node.find("{*}HitCandidates"):
                if item.findtext("{*}isBranch") == "true":
                    if edges:
                        # For a branch, Coverlet stores the source line in start and the ordinal in end.
                        location = (module, documents[int(item.findtext("{*}docIndex"))],
                                    int(item.findtext("{*}start")), int(item.findtext("{*}end")))
                        if location in edges:
                            edge_counters[module, len(counters)] = edges[location]
                    counters.append(None)
                else:
                    counters.append((documents[int(item.findtext("{*}docIndex"))],
                                     int(item.findtext("{*}start")), int(item.findtext("{*}end"))))
            modules[module] = counters
            node.clear()
    if not identifier or not modules:
        raise ValueError(f"Empty instrumentation map {path}")
    return identifier, modules


def reported_lines(path, calls=None, edges=None):
    """Require positive line coverage in the completed Coverlet report as well."""
    lines = set()
    targets = defaultdict(set)
    for key, call in (calls or {}).items():
        signature = (call["module"], call["path"], call["method"],
                     call["start"], call["offset"], call["endOffset"])
        targets[signature].add(key)
    seen = set()
    for module, documents in load(path).items():
        for document, classes in documents.items():
            source = source_path(document)
            if source:
                for methods in classes.values():
                    for name, method in methods.items():
                        if targets:
                            for branch in method["Branches"]:
                                location = (module.removesuffix(".dll"), source, branch["Line"], branch["Ordinal"])
                                signature = (module, source, name, branch["Line"],
                                             branch["Offset"], branch["EndOffset"])
                                if location in seen:
                                    edges.pop(location, None)
                                elif branch["Hits"] > 0 and signature in targets:
                                    edges[location] = targets[signature]
                                seen.add(location)
                        lines.update((module.removesuffix(".dll"), source, int(line))
                                     for line, count in method["Lines"].items() if count > 0)
    return lines


def read_hits(directory, name, wanted, calls=None):
    prefix = directory / (name.removesuffix("-focused") + "-coverage")
    passed = passing_tests(directory / (name + ".trx"))
    edges, edge_counters = {}, {}
    positive = reported_lines(prefix.with_suffix(".json"), calls, edges)
    identifier, modules = read_map(prefix.with_suffix(".xml"), edges, edge_counters)
    index = {}
    required = defaultdict(set)
    for module, counters in modules.items():
        for number, span in enumerate(counters):
            if span is None or span[0] not in wanted:
                continue
            source, start, end = span
            matches = [(source, line) for line in wanted[source]
                       if start <= line <= end and (module, source, line) in positive]
            if matches:
                index[module, number] = matches
                for key in matches:
                    required[module, key].add(number)
    hits = defaultdict(set)
    seen = set()
    for trace in sorted(directory.glob(prefix.name + "-*.jsonl")):
        with trace.open(encoding="utf-8") as stream:
            for record in map(json.loads, stream):
                if record["Identifier"] != identifier:
                    raise ValueError(f"Wrong Coverlet session in {trace}")
                test = record["FullName"]
                if test not in passed:
                    continue
                seen.add(test)
                for module, counters in record["Hits"].items():
                    # A line may contain both an event subscription and its lambda. Demand every
                    # overlapping sequence point from one case, not just the registration.
                    executed = set(counters)
                    measured = set()
                    for counter in counters:
                        for key in index.get((module, counter), ()):
                            if required[module, key] <= executed:
                                hits[key].add(test)
                                measured.add(key)
                    if edge_counters:
                        # Line and branch must belong to this case and this module, even in a split run.
                        for counter in counters:
                            for key in edge_counters.get((module, counter), ()):
                                if key[:2] in measured:
                                    hits[key].add(test)
    if not seen:
        raise ValueError(f"No passing cases matched {prefix}")
    return hits


def evaluate(row, systems, calls=None):
    """A positive line is insufficient if the expression could have short-circuited."""
    sites = []
    blockers = []
    for issue in row["platformIssues"]:
        if " uses the platform or file-system API " in issue or " imports " in issue:
            continue
        blockers.append(issue)
    for site in row["platformSites"]:
        key = (site["path"], site["line"])
        if site["conditional"]:
            key = (*key, site.get("column"))
        proof = (calls or {}).get(key)
        if proof and site["api"] != proof["api"]:
            raise ValueError(f"Mismatched API at {key}")
        tests = {system: sorted(hits.get(key, ())) for system, hits in systems.items()}
        # Keep OS checks on both desktops. Restrict only their statically dominated bodies.
        system = site.get("operatingSystem")
        if system not in (None, "windows", "linux", "macos"):
            raise ValueError(f"Unknown OS requirement at {key}")
        needed = ["windows", "linux"] if system is None else ([] if system == "macos" else [system])
        if "linux" in needed and site["requiresFlatpak"]:
            needed.append("flatpak")
        missing = [system for system in needed if not tests.get(system)]
        if needed and site["conditional"] and not proof:
            missing.append("branch proof")
        result = dict(site, tests=tests, required=needed, missing=missing)
        if site["conditional"]:
            result["branch"] = proof
            result["lineHits"] = {system: len(hits.get(key[:2], ())) for system, hits in systems.items()}
        sites.append(result)
    if not sites:
        blockers.append("No executable site resolved")
    return dict(source=row["source"], twin=row["twin"], blockers=blockers, sites=sites,
                covered=not blockers and all(not site["missing"] for site in sites))


def collect(directory, rows, calls=None):
    wanted = defaultdict(set)
    for row in rows:
        for site in row["platformSites"]:
            wanted[site["path"]].add(site["line"])
    windows = defaultdict(set)
    hosts = ("focused-1", "focused-2") if (directory / "focused-1.trx").exists() else ("focused",)
    for name in hosts:
        for location, tests in read_hits(directory, name, wanted, calls).items():
            windows[location].update(tests)
    systems = dict(windows=windows, linux=read_hits(directory, "linux-focused", wanted, calls))
    confined = directory / "flatpak-smoke" / "flatpak" / "routes"
    if (confined / "flatpak.trx").exists():
        smoke = load(confined.parent / "smoke.json")
        package = (confined / "app-id.txt").read_text(encoding="utf-8").strip()
        if not smoke["confined"] or not package or package != smoke["appId"]:
            raise ValueError("Confined tests and runtime smoke used different packages")
        systems["flatpak"] = read_hits(confined, "flatpak", wanted, calls)
    return [evaluate(row, systems, calls) for row in rows]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("composition", type=Path)
    parser.add_argument("receipt", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("--branch-review", type=Path, help="Reviewed call targets in the two portable PDBs")
    args = parser.parse_args()
    receipt = load(args.receipt)
    if not receipt.get("platformCoverage") or receipt["status"] != "passed" or receipt["partial"]:
        parser.error("Supply a passing gate receipt with -PlatformCoverage")
    legs = {leg["name"]: leg for leg in receipt["legs"]}
    for leg in ("focused", "linux"):
        if legs[leg]["status"] != "passed" or legs[leg].get("reusedFrom"):
            parser.error(f"Missing fresh {leg} results")
    composition = load(args.composition)
    if receipt["level"] == "Exit" and receipt["head"] != composition["analyzedCommit"]:
        parser.error("The inventory and the coverage run must describe the same commit")
    rows = [row for row in composition["components"] if row["platformIssues"]]
    calls = read_branch_review(args.branch_review, receipt["tree"]) if args.branch_review else {}
    results = collect(args.receipt.parent, rows, calls)
    report = dict(receipt=args.receipt.as_posix(), tree=receipt["tree"], head=receipt["head"],
                  composition=args.composition.as_posix(), level=receipt["level"], components=results)
    if args.branch_review:
        report["branchReview"] = args.branch_review.as_posix()
    args.output.write_text(json.dumps(report, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    print(f"{sum(row['covered'] for row in results)}/{len(results)} rows covered")


if __name__ == "__main__":
    main()
