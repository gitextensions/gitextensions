"""Regression tests for the platform route evidence join."""
# parity-scaffolding: keep synthetic coverage and TRX fixtures independent of the desktop gate.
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


if __name__ == "__main__":
    unittest.main()
