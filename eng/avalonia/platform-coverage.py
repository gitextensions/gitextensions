"""Join per-case Coverlet counters with the parity inventory and successful VSTest results."""

# parity-scaffolding: a suite-wide line hit alone cannot identify the passing test that exercised a route.
import argparse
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


def read_map(path):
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
            counters = []
            for item in node.find("{*}HitCandidates"):
                if item.findtext("{*}isBranch") == "true":
                    counters.append(None)
                else:
                    counters.append((documents[int(item.findtext("{*}docIndex"))],
                                     int(item.findtext("{*}start")), int(item.findtext("{*}end"))))
            modules[node.findtext("{*}Module")] = counters
            node.clear()
    if not identifier or not modules:
        raise ValueError(f"Empty instrumentation map {path}")
    return identifier, modules


def reported_lines(path):
    """Require positive line coverage in the completed Coverlet report as well."""
    lines = set()
    for module, documents in load(path).items():
        for document, classes in documents.items():
            source = source_path(document)
            if source:
                for methods in classes.values():
                    for method in methods.values():
                        lines.update((module.removesuffix(".dll"), source, int(line))
                                     for line, count in method["Lines"].items() if count > 0)
    return lines


def read_hits(directory, name, wanted):
    prefix = directory / (name.removesuffix("-focused") + "-coverage")
    passed = passing_tests(directory / (name + ".trx"))
    positive = reported_lines(prefix.with_suffix(".json"))
    identifier, modules = read_map(prefix.with_suffix(".xml"))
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
                    for counter in counters:
                        for key in index.get((module, counter), ()):
                            if required[module, key] <= executed:
                                hits[key].add(test)
    if not seen:
        raise ValueError(f"No passing cases matched {prefix}")
    return hits


def evaluate(row, systems):
    """A positive line is insufficient if the expression could have short-circuited."""
    sites = []
    blockers = []
    for issue in row["platformIssues"]:
        if " uses the platform or file-system API " in issue or " imports " in issue:
            continue
        blockers.append(issue)
    for site in row["platformSites"]:
        key = (site["path"], site["line"])
        tests = {system: sorted(hits.get(key, ())) for system, hits in systems.items()}
        needed = ["windows", "linux"]
        if site["requiresFlatpak"]:
            needed.append("flatpak")
        missing = [system for system in needed if not tests.get(system)]
        if site["conditional"]:
            missing.append("branch proof")
        sites.append(dict(site, tests=tests, missing=missing))
    if not sites:
        blockers.append("No executable site resolved")
    return dict(source=row["source"], twin=row["twin"], blockers=blockers, sites=sites,
                covered=not blockers and all(not site["missing"] for site in sites))


def collect(directory, rows):
    wanted = defaultdict(set)
    for row in rows:
        for site in row["platformSites"]:
            wanted[site["path"]].add(site["line"])
    windows = defaultdict(set)
    hosts = ("focused-1", "focused-2") if (directory / "focused-1.trx").exists() else ("focused",)
    for name in hosts:
        for location, tests in read_hits(directory, name, wanted).items():
            windows[location].update(tests)
    systems = dict(windows=windows, linux=read_hits(directory, "linux-focused", wanted))
    confined = directory / "flatpak-smoke" / "flatpak" / "routes"
    if (confined / "flatpak.trx").exists():
        smoke = load(confined.parent / "smoke.json")
        package = (confined / "app-id.txt").read_text(encoding="utf-8").strip()
        if not smoke["confined"] or not package or package != smoke["appId"]:
            raise ValueError("Confined tests and runtime smoke used different packages")
        systems["flatpak"] = read_hits(confined, "flatpak", wanted)
    return [evaluate(row, systems) for row in rows]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("composition", type=Path)
    parser.add_argument("receipt", type=Path)
    parser.add_argument("output", type=Path)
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
    results = collect(args.receipt.parent, rows)
    report = dict(receipt=args.receipt.as_posix(), tree=receipt["tree"], head=receipt["head"],
                  composition=args.composition.as_posix(), level=receipt["level"], components=results)
    args.output.write_text(json.dumps(report, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    print(f"{sum(row['covered'] for row in results)}/{len(results)} rows covered")


if __name__ == "__main__":
    main()
