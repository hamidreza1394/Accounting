#!/usr/bin/env python3
"""Fail-closed comparison of MTP TRX skipped-test identities with a reviewed baseline."""
from __future__ import annotations

import argparse
import json
import re
import sys
import uuid
from pathlib import Path

import defusedxml.ElementTree as ET  # TRX is untrusted input: no DTD, entity or XML-bomb expansion
from defusedxml import DefusedXmlException

TRX_NS = {"t": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}
TRX_SUFFIX = re.compile(r"^(?P<assembly>.+?)_net[0-9]+\.[0-9]+_.+\.trx$")


def _identity(assembly: str, name: str) -> str:
    return f"{assembly}::{name}"


def _load_baseline(path: Path) -> dict:
    try:
        data = json.loads(path.read_text(encoding="utf-8"))
    except (OSError, UnicodeError, json.JSONDecodeError) as exc:
        raise ValueError(f"cannot read baseline: {exc}") from exc
    if not isinstance(data, dict) or data.get("version") != 1 or not isinstance(data.get("suites"), dict):
        raise ValueError("baseline must contain version=1 and a suites object")
    return data


def _parse_report(path: Path) -> tuple[str, set[str], list[str]]:
    errors: list[str] = []
    match = TRX_SUFFIX.fullmatch(path.name)
    if not match:
        return "", set(), [f"invalid TRX report filename: {path.name}"]
    assembly = match.group("assembly")
    try:
        root = ET.parse(path).getroot()
    except (OSError, ET.ParseError, DefusedXmlException) as exc:
        return assembly, set(), [f"cannot parse TRX report {path.name}: {exc}"]

    expected_root = f"{{{TRX_NS['t']}}}TestRun"
    if root.tag != expected_root:
        errors.append(f"invalid TRX root element in {path.name}")
    summary = root.find("t:ResultSummary", TRX_NS)
    if summary is None or summary.attrib.get("outcome") != "Completed":
        errors.append(f"TRX report {path.name} is not completed")
    counters = summary.find("t:Counters", TRX_NS) if summary is not None else None
    if counters is None:
        errors.append(f"TRX report {path.name} has no result counters")

    definitions = root.findall("t:TestDefinitions/t:UnitTest", TRX_NS)
    definition_ids: set[str] = set()
    for definition in definitions:
        test_id = definition.attrib.get("id", "")
        try:
            uuid.UUID(test_id)
        except (ValueError, AttributeError, TypeError):
            errors.append(f"invalid test definition id in {path.name}: {test_id!r}")
            continue
        if test_id in definition_ids:
            errors.append(f"duplicate test definition id in {path.name}: {test_id}")
        definition_ids.add(test_id)

    entries = root.findall("t:TestEntries/t:TestEntry", TRX_NS)
    for entry in entries:
        test_id = entry.attrib.get("testId", "")
        if test_id not in definition_ids:
            errors.append(f"test entry has no matching definition in {path.name}: {test_id!r}")

    results = root.findall("t:Results/t:UnitTestResult", TRX_NS)
    if not results:
        errors.append(f"TRX report {path.name} contains no test results")
    if len(entries) != len(results):
        errors.append(f"TRX report {path.name} has {len(results)} results but {len(entries)} test entries")

    skipped: set[str] = set()
    seen_skips: set[str] = set()
    skipped_count = 0
    for result in results:
        test_id = result.attrib.get("testId", "")
        test_name = result.attrib.get("testName", "").strip()
        try:
            uuid.UUID(test_id)
        except (ValueError, AttributeError):
            errors.append(f"invalid result test id in {path.name}: {test_id!r}")
        if test_id not in definition_ids:
            errors.append(f"result has no matching test definition in {path.name}: {test_id!r}")
        if not test_name:
            errors.append(f"result has empty test name in {path.name}")
        outcome = result.attrib.get("outcome", "")
        if outcome not in {"Passed", "NotExecuted"}:
            errors.append(f"unexpected test outcome in successful TRX report {path.name}: {outcome!r}")
        if outcome == "NotExecuted":
            skipped_count += 1
            if not test_name:
                continue
            identity = _identity(assembly, test_name)
            if identity in seen_skips:
                errors.append(f"duplicate skipped identity in {path.name}: {identity}")
            seen_skips.add(identity)
            skipped.add(identity)

    if counters is not None:
        try:
            total = int(counters.attrib["total"])
            not_executed = int(counters.attrib["notExecuted"])
        except (KeyError, ValueError):
            errors.append(f"TRX report {path.name} has invalid total/notExecuted counters")
        else:
            if total != len(results):
                errors.append(f"TRX report {path.name} counter total={total} but contains {len(results)} results")
            try:
                executed = int(counters.attrib["executed"])
            except (KeyError, ValueError):
                errors.append(f"TRX report {path.name} has an invalid executed counter")
            else:
                if executed + not_executed != total:
                    errors.append(
                        f"TRX report {path.name} counters are incomplete: "
                        f"executed={executed} + notExecuted={not_executed} != total={total}"
                    )
            if not_executed != skipped_count:
                errors.append(
                    f"TRX report {path.name} counter notExecuted={not_executed} "
                    f"but contains {skipped_count} NotExecuted results"
                )
    return assembly, skipped, errors


def evaluate_suite(suite: str, baseline: dict, trx_dir: Path) -> list[str]:
    errors: list[str] = []
    suites = baseline.get("suites")
    config = suites.get(suite) if isinstance(suites, dict) else None
    if not isinstance(config, dict):
        return [f"baseline has no suite named {suite!r}"]
    reports = config.get("reports")
    expected = config.get("skipped")
    if not isinstance(reports, list) or not reports or any(not isinstance(x, str) or not x for x in reports):
        return [f"baseline suite {suite!r} must declare a non-empty reports list"]
    if len(set(reports)) != len(reports):
        errors.append(f"baseline suite {suite!r} contains duplicate report names")
    for report_name in reports:
        if Path(report_name).name != report_name or not report_name.endswith(".trx"):
            errors.append(f"baseline suite {suite!r} contains an unsafe TRX report name: {report_name!r}")
    if not isinstance(expected, list):
        return [f"baseline suite {suite!r} must declare a skipped list"]

    expected_ids: set[str] = set()
    for item in expected:
        if not isinstance(item, dict):
            errors.append(f"baseline suite {suite!r} contains an invalid skip entry")
            continue
        assembly, name, reason = item.get("assembly"), item.get("name"), item.get("reason")
        if not all(isinstance(value, str) and value.strip() for value in (assembly, name, reason)):
            errors.append(f"baseline suite {suite!r} contains an incomplete skip identity/reason")
            continue
        identity = _identity(assembly.strip(), name.strip())
        if identity in expected_ids:
            errors.append(f"baseline suite {suite!r} contains duplicate identity: {identity}")
        expected_ids.add(identity)

    if not trx_dir.is_dir():
        return errors + [f"TRX results directory does not exist: {trx_dir}"]
    actual_files = sorted(p.name for p in trx_dir.glob("*.trx") if p.is_file())
    expected_files = sorted(reports)
    for name in sorted(set(expected_files) - set(actual_files)):
        errors.append(f"missing TRX report for {suite}: {name}")
    for name in sorted(set(actual_files) - set(expected_files)):
        errors.append(f"unexpected TRX report for {suite}: {name}")

    actual_ids: set[str] = set()
    for name in expected_files:
        if Path(name).name != name or not name.endswith(".trx"):
            continue
        path = trx_dir / name
        if path.is_symlink():
            errors.append(f"TRX report {name} for {suite} is a symbolic link; reports must be regular files inside the results directory")
            continue
        if not path.is_file():
            continue
        _, identities, report_errors = _parse_report(path)
        errors.extend(report_errors)
        overlap = actual_ids.intersection(identities)
        for identity in sorted(overlap):
            errors.append(f"duplicate skipped identity across reports in {suite}: {identity}")
        actual_ids.update(identities)

    for identity in sorted(actual_ids - expected_ids):
        errors.append(f"unexpected skipped test in {suite}: {identity}")
    # A baseline skip that no longer occurs is allowed: the allowlist is a maximum set.
    return errors


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--baseline", required=True, type=Path)
    parser.add_argument("--suite", required=True)
    parser.add_argument("--trx-dir", required=True, type=Path)
    args = parser.parse_args()
    try:
        baseline = _load_baseline(args.baseline)
    except ValueError as exc:
        print(f"skip identity gate: {exc}", file=sys.stderr)
        return 2
    errors = evaluate_suite(args.suite, baseline, args.trx_dir)
    if errors:
        for error in errors:
            print(f"::error title=Skipped-test identity gate::{error}")
        return 1
    print(f"Skipped-test identities for suite {args.suite!r} match the reviewed baseline.")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
