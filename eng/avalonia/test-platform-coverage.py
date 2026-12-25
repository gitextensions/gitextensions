"""Regression tests for the platform route evidence join."""
# parity-scaffolding: keep synthetic coverage and TRX fixtures independent of the desktop gate.
from contextlib import chdir
import hashlib
import json
from pathlib import Path
import runpy
from tempfile import TemporaryDirectory
import unittest


coverage = runpy.run_path(str(Path(__file__).with_name("platform-coverage.py")))


class PlatformCoverageTests(unittest.TestCase):
    def test_requires_confined_hits_and_rejects_ambiguous_lines(self):
        site = dict(path="View.cs", line=8, requiresFlatpak=True, conditional=False)
        row = dict(source="Source.cs", twin="View.cs", platformIssues=[], platformSites=[site])
        hits = {("View.cs", 8): {"Tests.Route"}}
        systems = dict(windows=hits, linux=hits)
        evaluate = coverage["evaluate"]
        self.assertEqual(evaluate(row, systems)["sites"][0]["missing"], ["flatpak"])
        systems["flatpak"] = hits
        self.assertTrue(evaluate(row, systems)["covered"])
        site["conditional"] = True
        self.assertFalse(evaluate(row, systems)["covered"])
        row["platformSites"] = []
        self.assertFalse(evaluate(row, systems)["covered"])

    def test_os_conditions_need_both_desktops_and_only_applicable_bodies_need_hits(self):
        check = dict(path="View.cs", line=7, requiresFlatpak=False, conditional=False)
        body = dict(check, line=8, requiresFlatpak=True, operatingSystem="windows")
        row = dict(source="Source.cs", twin="View.cs", platformIssues=[], platformSites=[check, body])
        systems = dict(windows={("View.cs", 7): {"Check"}, ("View.cs", 8): {"Run"}}, linux={})
        evaluate = coverage["evaluate"]
        self.assertFalse(evaluate(row, systems)["covered"])
        systems["linux"]["View.cs", 7] = {"Check"}
        self.assertTrue(evaluate(row, systems)["covered"])
        body["operatingSystem"] = "linux"
        self.assertEqual(evaluate(row, systems)["sites"][1]["missing"], ["linux", "flatpak"])
        body["operatingSystem"] = "macos"
        body["conditional"] = True
        self.assertTrue(evaluate(row, systems)["covered"])
        body["operatingSystem"] = "typo"
        with self.assertRaises(ValueError):
            evaluate(row, systems)

    def test_requires_a_passing_case_and_all_line_counters_in_the_same_session(self):
        with TemporaryDirectory() as temporary:
            directory = Path(temporary)
            (directory / "focused.trx").write_text("""
                <TestRun xmlns="urn:trx">
                  <UnitTest id="a"><TestMethod className="Tests" name="Pass"/></UnitTest>
                  <UnitTest id="b"><TestMethod className="Tests" name="Skip"/></UnitTest>
                  <UnitTestResult testId="a" outcome="Passed"/>
                  <UnitTestResult testId="b" outcome="NotExecuted"/>
                </TestRun>""")
            (directory / "focused-coverage.xml").write_text("""
                <CoveragePrepareResult xmlns="urn:map"><Identifier>id</Identifier>
                  <InstrumenterResult>
                    <Module>App</Module>
                    <Documents><Pair><Key>C:\\repo\\src\\View.cs</Key><Value><Index>0</Index></Value></Pair></Documents>
                    <HitCandidates>
                      <HitCandidate><docIndex>0</docIndex><start>7</start><end>8</end></HitCandidate>
                      <HitCandidate><isBranch>true</isBranch></HitCandidate>
                      <HitCandidate><docIndex>0</docIndex><start>8</start><end>8</end></HitCandidate>
                    </HitCandidates>
                  </InstrumenterResult>
                </CoveragePrepareResult>""")
            trace = directory / "focused-coverage-123.jsonl"
            report = directory / "focused-coverage.json"
            report.write_text(json.dumps({"App.dll": {"/home/src/repo/src/View.cs": {
                "View": {"Run": {"Lines": {"7": 0, "8": 1}}}}}}))

            def read_hits(name, session, counters):
                record = dict(FullName="Tests." + name, Identifier=session, Hits={"App": counters})
                trace.write_text(json.dumps(record) + "\n")
                return coverage["read_hits"](directory, "focused", {"src/View.cs": {7, 8}})

            with self.assertRaises(ValueError):
                read_hits("Skip", "id", [0, 2])
            self.assertFalse(read_hits("Pass", "id", [0, 1]))
            self.assertEqual(read_hits("Pass", "id", [0, 2]), {("src/View.cs", 8): {"Tests.Pass"}})
            with self.assertRaises(ValueError):
                read_hits("Pass", "different", [0, 2])


    def test_short_circuit_requires_the_same_case_to_hit_the_line_and_reviewed_branch(self):
        with TemporaryDirectory() as temporary:
            directory = Path(temporary)
            (directory / "focused.trx").write_text("""
                <TestRun xmlns="urn:trx">
                  <UnitTest id="a"><TestMethod className="Tests" name="Left"/></UnitTest>
                  <UnitTest id="b"><TestMethod className="Tests" name="Right"/></UnitTest>
                  <UnitTestResult testId="a" outcome="Passed"/>
                  <UnitTestResult testId="b" outcome="Passed"/>
                </TestRun>""")
            (directory / "focused-coverage.xml").write_text("""
                <CoveragePrepareResult xmlns="urn:map"><Identifier>id</Identifier>
                  <InstrumenterResult>
                    <Module>App</Module>
                    <Documents><Pair><Key>/repo/src/View.cs</Key><Value><Index>0</Index></Value></Pair></Documents>
                    <HitCandidates>
                      <HitCandidate><docIndex>0</docIndex><start>7</start><end>8</end></HitCandidate>
                      <HitCandidate><docIndex>0</docIndex><isBranch>true</isBranch><start>7</start><end>5</end></HitCandidate>
                    </HitCandidates>
                  </InstrumenterResult>
                </CoveragePrepareResult>""")
            branch = dict(Line=7, Ordinal=5, Offset=20, EndOffset=29, Hits=1)
            trace = directory / "focused-coverage-123.jsonl"
            key = ("src/View.cs", 8, 12)
            calls = {key: dict(path=key[0], module="App.dll", method="Run", start=7, offset=20, endOffset=29)}

            def run(first, second):
                method = dict(Lines={"7": 1, "8": 1}, Branches=[branch])
                (directory / "focused-coverage.json").write_text(json.dumps({
                    "App.dll": {"/repo/src/View.cs": {"View": {"Run": method}}}}))
                trace.write_text("".join(
                    json.dumps(dict(FullName="Tests." + name, Identifier="id", Hits={"App": counters})) + "\n"
                    for name, counters in (("Left", first), ("Right", second))))
                return coverage["read_hits"](directory, "focused", {key[0]: {8}}, calls)

            self.assertNotIn(key, run([0], [1]))
            self.assertEqual(run([0], [0, 1])[key], {"Tests.Right"})
            branch["Hits"] = 0
            self.assertNotIn(key, run([0, 1], [0, 1]))
            branch.update(Hits=1, EndOffset=33)
            self.assertNotIn(key, run([0, 1], []))

    def test_review_requires_matching_symbols_and_a_direct_branch_to_the_call(self):
        with TemporaryDirectory() as temporary:
            folder = Path(temporary)
            source = "src/View.cs"
            data = b"if (ok && File.Exists(path))"
            call = dict(module="App.dll", method="Run", path=source, line=1, column=11, api="File",
                        start=1, offset=5, endOffset=9, operation=10, operand="System.IO.File::Exists")
            point = dict(path=source, module="App.dll", method="Run", StartLine=1, EndLine=1,
                         StartColumn=1, EndColumn=28, hash=hashlib.sha256(data).hexdigest(), code=[
                             dict(Offset=5, flow="Cond_Branch", target=16),
                             dict(Offset=9, flow="Next"),
                             dict(Offset=10, op="call", operand=call["operand"])])
            il = folder / "il.jsonl"
            report = folder / "review.json"

            def read():
                il.write_text(json.dumps(point))
                proof = dict(path=il.as_posix(), sha256=hashlib.sha256(il.read_bytes()).hexdigest())
                report.write_text(json.dumps(dict(tree="abc", windows=proof, linux=proof, calls=[call])))
                return coverage["read_branch_review"](report, "abc")

            with chdir(folder):
                Path("src").mkdir()
                Path(source).write_bytes(data)
                self.assertIn((source, 1, 11), read())
                point["code"][1]["flow"] = "Cond_Branch"
                with self.assertRaises(ValueError):
                    read()
                point["code"][1]["flow"] = "Next"
                point["hash"] = "wrong source"
                with self.assertRaises(ValueError):
                    read()



if __name__ == "__main__":
    unittest.main()
