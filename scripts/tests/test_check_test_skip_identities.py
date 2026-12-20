#!/usr/bin/env python3
"""Behavioral tests for the TRX skipped-test identity gate (stdlib only)."""
import importlib.util
import tempfile
import unittest
import xml.etree.ElementTree as ET
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
SPEC = importlib.util.spec_from_file_location(
    "check_test_skip_identities",
    ROOT / "scripts" / "check_test_skip_identities.py",
)
MODULE = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(MODULE)

NS = "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"


def trx(report_name, results, definitions=None, summary="Completed"):
    root = ET.Element(f"{{{NS}}}TestRun")
    definitions_node = ET.SubElement(root, f"{{{NS}}}TestDefinitions")
    definition_rows = definitions if definitions is not None else [(test_id, name) for test_id, name, _ in results]
    for test_id, name in definition_rows:
        unit = ET.SubElement(definitions_node, f"{{{NS}}}UnitTest", {"id": test_id, "name": name})
        ET.SubElement(unit, f"{{{NS}}}Execution", {"id": "execution"})
        ET.SubElement(unit, f"{{{NS}}}TestMethod", {"name": name, "className": "Example.Tests"})
    results_node = ET.SubElement(root, f"{{{NS}}}Results")
    for test_id, name, outcome in results:
        result = ET.SubElement(
            results_node,
            f"{{{NS}}}UnitTestResult",
            {"testId": test_id, "testName": name, "outcome": outcome},
        )
        if outcome == "NotExecuted":
            output = ET.SubElement(result, f"{{{NS}}}Output")
            ET.SubElement(output, f"{{{NS}}}StdOut").text = "Windows-only test"
    entries = ET.SubElement(root, f"{{{NS}}}TestEntries")
    for test_id, _ in definition_rows:
        ET.SubElement(entries, f"{{{NS}}}TestEntry", {"testId": test_id, "executionId": "execution"})
    summary_node = ET.SubElement(root, f"{{{NS}}}ResultSummary", {"outcome": summary})
    ET.SubElement(summary_node, f"{{{NS}}}Counters", {
        "total": str(len(results)),
        "executed": str(sum(1 for _, _, o in results if o != "NotExecuted")),
        "passed": str(sum(1 for _, _, o in results if o == "Passed")),
        "failed": "0",
        "notExecuted": str(sum(1 for _, _, o in results if o == "NotExecuted")),
    })
    return ET.tostring(root, encoding="utf-8", xml_declaration=True)


class SkipIdentityGateTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.trx_dir = self.root / "trx"
        self.trx_dir.mkdir()
        self.report = "Example.Tests_net10.0_x64.trx"
        self.old = ("11111111-1111-4111-8111-111111111111", "Example.Tests.WindowsOnly")
        self.other = ("22222222-2222-4222-8222-222222222222", "Example.Tests.Other")
        self.baseline = {
            "version": 1,
            "suites": {
                "example": {
                    "reports": [self.report],
                    "skipped": [{
                        "assembly": "Example.Tests",
                        "name": self.old[1],
                        "reason": "Windows-only test",
                    }],
                }
            },
        }

    def write_report(self, rows, definitions=None, filename=None, summary="Completed"):
        path = self.trx_dir / (filename or self.report)
        path.write_bytes(trx(path.name, rows, definitions, summary))
        return path

    def evaluate(self, baseline=None):
        return MODULE.evaluate_suite(
            "example",
            self.baseline if baseline is None else baseline,
            self.trx_dir,
        )

    def test_unchanged_baseline_passes(self):
        self.write_report([(self.old[0], self.old[1], "NotExecuted"), (self.other[0], self.other[1], "Passed")])
        self.assertEqual(self.evaluate(), [])

    def test_removed_skip_is_allowed(self):
        self.write_report([(self.old[0], self.old[1], "Passed"), (self.other[0], self.other[1], "Passed")])
        self.assertEqual(self.evaluate(), [])

    def test_new_skip_replacing_old_skip_fails_even_when_count_is_unchanged(self):
        self.write_report([(self.old[0], self.old[1], "Passed"), (self.other[0], self.other[1], "NotExecuted")])
        errors = self.evaluate()
        self.assertTrue(any("unexpected skipped test" in error for error in errors), errors)

    def test_additional_skip_fails(self):
        self.write_report([(self.old[0], self.old[1], "NotExecuted"), (self.other[0], self.other[1], "NotExecuted")])
        self.assertTrue(any("unexpected skipped test" in e for e in self.evaluate()))

    def test_duplicate_skipped_identity_fails(self):
        self.write_report([
            (self.old[0], self.old[1], "NotExecuted"),
            (self.old[0], self.old[1], "NotExecuted"),
        ])
        self.assertTrue(any("duplicate skipped identity" in e for e in self.evaluate()))

    def test_missing_definition_fails(self):
        self.write_report([(self.old[0], self.old[1], "NotExecuted")], definitions=[])
        self.assertTrue(any("no matching test definition" in e for e in self.evaluate()))

    def test_invalid_id_with_valid_name_fails(self):
        self.write_report([("not-a-guid", self.old[1], "NotExecuted")], definitions=[("not-a-guid", self.old[1])])
        errors = self.evaluate()
        self.assertTrue(any("invalid test definition id" in e for e in errors))
        self.assertTrue(any("invalid result test id" in e for e in errors))
        self.assertFalse(any("empty test name" in e for e in errors))

    def test_empty_name_with_valid_id_fails(self):
        self.write_report([(self.old[0], "", "NotExecuted")], definitions=[(self.old[0], "")])
        errors = self.evaluate()
        self.assertTrue(any("empty test name" in e for e in errors))
        self.assertFalse(any("invalid test definition id" in e or "invalid result test id" in e for e in errors))

    def test_symlinked_report_is_rejected(self):
        outside = self.root / "outside"
        outside.mkdir()
        real = outside / self.report
        real.write_bytes(trx(self.report, [(self.old[0], self.old[1], "NotExecuted")]))
        (self.trx_dir / self.report).symlink_to(real)
        self.assertTrue(any("symbolic link" in e for e in self.evaluate()))

    def test_corrupt_report_fails(self):
        (self.trx_dir / self.report).write_text("<TestRun>", encoding="utf-8")
        self.assertTrue(any("cannot parse TRX" in e for e in self.evaluate()))

    def test_incomplete_report_fails(self):
        self.write_report([(self.old[0], self.old[1], "NotExecuted")], summary="InProgress")
        self.assertTrue(any("not completed" in e for e in self.evaluate()))

    def test_missing_report_fails(self):
        self.assertTrue(any("missing TRX report" in e for e in self.evaluate()))

    def test_inconsistent_counters_fail(self):
        path = self.write_report([(self.old[0], self.old[1], "NotExecuted")])
        tree = ET.parse(path)
        counters = tree.getroot().find("t:ResultSummary/t:Counters", {"t": NS})
        counters.set("executed", "5")  # executed(5) + notExecuted(1) != total(1)
        tree.write(path, encoding="utf-8", xml_declaration=True)
        self.assertTrue(any("counters are incomplete" in e for e in self.evaluate()))

    def test_report_with_entity_declaration_is_rejected_not_expanded(self):
        bomb = (
            '<?xml version="1.0"?><!DOCTYPE TestRun [<!ENTITY a "aaaa"><!ENTITY b "&a;&a;&a;&a;">]>'
            '<TestRun>&b;</TestRun>'
        )
        (self.trx_dir / self.report).write_text(bomb, encoding="utf-8")
        self.assertTrue(any("cannot parse TRX" in e for e in self.evaluate()))

    def test_failed_outcome_in_completed_report_fails(self):
        self.write_report([(self.old[0], self.old[1], "Failed")])
        self.assertTrue(any("unexpected test outcome" in e for e in self.evaluate()))

    def test_unexpected_report_fails(self):
        self.write_report([(self.old[0], self.old[1], "NotExecuted")])
        (self.trx_dir / "Unexpected_net10.0_x64.trx").write_bytes(
            trx("Unexpected", [(self.other[0], self.other[1], "Passed")])
        )
        self.assertTrue(any("unexpected TRX report" in e for e in self.evaluate()))

    def test_unsafe_baseline_report_path_fails(self):
        self.baseline["suites"]["example"]["reports"] = ["../outside.trx"]
        self.assertTrue(any("unsafe TRX report name" in e for e in self.evaluate()))

    def test_multiple_reports_merge_as_one_suite(self):
        second = "Second.Tests_net10.0_x64.trx"
        self.baseline["suites"]["example"]["reports"].append(second)
        self.write_report([(self.old[0], self.old[1], "NotExecuted")])
        self.write_report([(self.other[0], self.other[1], "Passed")], filename=second)
        self.assertEqual(self.evaluate(), [])


if __name__ == "__main__":
    unittest.main()
