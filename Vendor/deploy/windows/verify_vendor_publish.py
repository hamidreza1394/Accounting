#!/usr/bin/env python3
"""Fail-closed verifier for the Vendor Windows publish artifact (Issue #768 phase 4).

The Vendor publish package is its own trust boundary (D-041): it must contain the
Vendor host and its three first-party assemblies, and nothing else -- no Customer
assembly, no source/development file, no configuration file, no secret material,
no private key.

This guard is deliberately independent of the Customer publish guard (D-041 G2).
It reads only `vendor-publish-policy.json` next to itself and the artifact
directory it is pointed at, and it never reads, edits or relaxes the Customer
allow-list or the Customer publish script.

Design rules:
  * deny wins over allow -- deny rules are evaluated first and are never bypassed;
  * allow rules are explicit: an assembly that is not listed is a violation;
  * an assembly named `Microsoft.*`/`System.*` is not trusted by its name: it must
    also be referenced by `Faranou.Vendor.Host.deps.json`, and every DLL on disk must
    be referenced there. A renamed rogue file is therefore rejected both ways;
  * secret scanning is extension-agnostic: private-key markers are searched in every
    file, including binaries, so renaming a key to `notes.txt` does not help;
  * exactly one script may ship -- the official install/upgrade script named in
    `allowedDeployScripts` (D-136) -- and every other `.ps1/.psm1/.psd1/.bat/.cmd/
    .vbs/.sh` file is rejected, so an injected script cannot hide behind a renamed file.

Exit codes: 0 = artifact accepted, 1 = policy violation(s), 2 = usage or I/O error.
The output is ASCII so it stays readable in any console, Service/CI log or code page.

Usage:
    python3 Vendor/deploy/windows/verify_vendor_publish.py \
        --artifact artifacts/vendor-publish-win-x64 \
        [--policy Vendor/deploy/windows/vendor-publish-policy.json] \
        [--write-inventory artifacts/vendor-publish-inventory.json] \
        [--expect-inventory shipped-inventory.json] \
        [--quiet]

The optional inventory file records path/size/sha256 for release evidence and for
verifying a package that was shipped earlier (`--expect-inventory`).
"""

from __future__ import annotations

import argparse
import fnmatch
import hashlib
import json
import re
import sys
from dataclasses import dataclass, field
from pathlib import Path
from typing import Iterable, Sequence

EXIT_OK = 0
EXIT_VIOLATION = 1
EXIT_USAGE = 2

POLICY_SCHEMA_VERSION = 1
DEFAULT_POLICY_NAME = "vendor-publish-policy.json"
DEPENDENCY_MANIFEST_NAME = "Faranou.Vendor.Host.deps.json"

# Script file types: only the deployment scripts named in the policy may ship.
SCRIPT_EXTENSIONS = frozenset({".ps1", ".psm1", ".psd1", ".bat", ".cmd", ".vbs", ".sh"})

# Directories the guard walks. Everything under the artifact root is inspected; the
# walker only skips nothing, because "hidden" files are exactly where leftovers hide.


@dataclass(frozen=True)
class Violation:
    code: str
    path: str
    message: str

    def render(self) -> str:
        return f"[{self.code}] {self.path}: {self.message}"


@dataclass
class Policy:
    runtime_identifier: str
    required_files: tuple[str, ...]
    required_patterns: tuple[str, ...]
    allowed_assemblies: frozenset[str]
    allowed_assembly_prefixes: tuple[str, ...]
    denied_assemblies: frozenset[str]
    denied_assembly_prefixes: tuple[str, ...]
    allowed_executables: frozenset[str]
    allowed_deploy_scripts: frozenset[str]
    allowed_json_suffixes: tuple[str, ...]
    denied_file_names: frozenset[str]
    denied_path_segments: frozenset[str]
    denied_extensions: frozenset[str]
    content_patterns_all_text: tuple[re.Pattern[str], ...]
    content_patterns_config: tuple[re.Pattern[str], ...]
    config_suffixes: tuple[str, ...]
    external_asset_patterns: tuple[re.Pattern[str], ...]
    max_text_scan_bytes: int
    raw: dict = field(default_factory=dict)


def _require(mapping: dict, key: str) -> object:
    if key not in mapping:
        raise ValueError(f"policy is missing required key '{key}'")
    return mapping[key]


def _string_tuple(mapping: dict, key: str) -> tuple[str, ...]:
    value = _require(mapping, key)
    if not isinstance(value, list) or not all(isinstance(item, str) for item in value):
        raise ValueError(f"policy key '{key}' must be a list of strings")
    return tuple(value)


def _pattern_tuple(mapping: dict, key: str) -> tuple[re.Pattern[str], ...]:
    patterns = []
    for expression in _string_tuple(mapping, key):
        try:
            patterns.append(re.compile(expression, re.IGNORECASE))
        except re.error as error:  # pragma: no cover - policy authoring mistake
            raise ValueError(f"policy pattern '{expression}' is not valid: {error}") from error
    return tuple(patterns)


def load_policy(policy_path: Path) -> Policy:
    """Loads and validates the policy. Any structural problem is a hard failure."""
    try:
        document = json.loads(policy_path.read_text(encoding="utf-8"))
    except OSError as error:
        raise ValueError(f"cannot read policy '{policy_path}': {error}") from error
    except json.JSONDecodeError as error:
        raise ValueError(f"policy '{policy_path}' is not valid JSON: {error}") from error

    if not isinstance(document, dict):
        raise ValueError(f"policy '{policy_path}' must contain a JSON object")
    schema_version = _require(document, "schemaVersion")
    if schema_version != POLICY_SCHEMA_VERSION:
        raise ValueError(
            f"unsupported policy schemaVersion {schema_version!r}; this guard understands {POLICY_SCHEMA_VERSION}"
        )

    runtime_identifier = _require(document, "runtimeIdentifier")
    if not isinstance(runtime_identifier, str) or not runtime_identifier:
        raise ValueError("policy key 'runtimeIdentifier' must be a non-empty string")

    max_scan = document.get("maxTextScanBytes", 8388608)
    if not isinstance(max_scan, int) or max_scan <= 0:
        raise ValueError("policy key 'maxTextScanBytes' must be a positive integer")

    return Policy(
        runtime_identifier=runtime_identifier,
        required_files=_string_tuple(document, "requiredFiles"),
        required_patterns=_string_tuple(document, "requiredFilePatterns"),
        allowed_assemblies=frozenset(name.lower() for name in _string_tuple(document, "allowedAssemblies")),
        allowed_assembly_prefixes=tuple(prefix.lower() for prefix in _string_tuple(document, "allowedAssemblyPrefixes")),
        denied_assemblies=frozenset(name.lower() for name in _string_tuple(document, "deniedAssemblies")),
        denied_assembly_prefixes=tuple(prefix.lower() for prefix in _string_tuple(document, "deniedAssemblyPrefixes")),
        allowed_executables=frozenset(name.lower() for name in _string_tuple(document, "allowedExecutables")),
        allowed_deploy_scripts=frozenset(
            name.lower() for name in _string_tuple(document, "allowedDeployScripts")
        ),
        allowed_json_suffixes=tuple(suffix.lower() for suffix in _string_tuple(document, "allowedJsonNameSuffixes")),
        denied_file_names=frozenset(name.lower() for name in _string_tuple(document, "deniedFileNames")),
        denied_path_segments=frozenset(segment.lower() for segment in _string_tuple(document, "deniedPathSegments")),
        denied_extensions=frozenset(extension.lower() for extension in _string_tuple(document, "deniedExtensions")),
        content_patterns_all_text=_pattern_tuple(document, "deniedContentPatternsAllTextFiles"),
        content_patterns_config=_pattern_tuple(document, "deniedContentPatternsConfigFiles"),
        config_suffixes=tuple(suffix.lower() for suffix in _string_tuple(document, "configFileExtensions")),
        external_asset_patterns=_pattern_tuple(document, "externalAssetPatterns"),
        max_text_scan_bytes=max_scan,
        raw=document,
    )


def _relative(path: Path, root: Path) -> str:
    return path.relative_to(root).as_posix()


def collect_files(root: Path) -> list[Path]:
    """Every regular file under the artifact root, sorted, including dotted ones."""
    return sorted((path for path in root.rglob("*") if path.is_file()), key=lambda item: _relative(item, root))


def _is_denied_segment(relative: str, policy: Policy) -> str | None:
    for segment in relative.split("/")[:-1]:
        if segment.lower() in policy.denied_path_segments:
            return segment
    return None


def _assembly_name(path: Path) -> str:
    return path.name[: -len(path.suffix)]


def _deny_assembly(name: str, policy: Policy) -> str | None:
    lowered = name.lower()
    if lowered in policy.denied_assemblies:
        return f"assembly '{name}' belongs to the Customer/local application, not to the Vendor package"
    for prefix in policy.denied_assembly_prefixes:
        if lowered.startswith(prefix):
            return f"assembly '{name}' matches denied prefix '{prefix}' (Customer/Vendor boundary, D-041)"
    return None


def _allow_assembly(name: str, policy: Policy) -> bool:
    lowered = name.lower()
    if lowered in policy.allowed_assemblies:
        return True
    return any(lowered.startswith(prefix) for prefix in policy.allowed_assembly_prefixes)


def _deps_asset_names(deps_path: Path) -> tuple[set[str], set[str]]:
    """Returns (asset file base names, library names) referenced by the dependency manifest."""
    document = json.loads(deps_path.read_text(encoding="utf-8"))
    if not isinstance(document, dict):
        raise ValueError(f"{deps_path.name} must contain a JSON object")

    asset_names: set[str] = set()
    for target in (document.get("targets") or {}).values():
        if not isinstance(target, dict):
            continue
        for library in target.values():
            if not isinstance(library, dict):
                continue
            for section in ("runtime", "runtimeTargets", "native", "resources"):
                entries = library.get(section)
                if not isinstance(entries, dict):
                    continue
                for asset in entries:
                    asset_names.add(Path(asset).name.lower())

    library_names: set[str] = set()
    for key in document.get("libraries") or {}:
        library_names.add(str(key).split("/", 1)[0].lower())

    return asset_names, library_names


def _scan_text(text: str, policy: Policy, relative: str) -> list[Violation]:
    violations: list[Violation] = []
    for pattern in policy.content_patterns_all_text:
        match = pattern.search(text)
        if match:
            violations.append(
                Violation(
                    "content_forbidden",
                    relative,
                    f"forbidden content pattern /{pattern.pattern}/ found (matched '{match.group(0)[:40]}')",
                )
            )
    if any(relative.lower().endswith(suffix) for suffix in policy.config_suffixes):
        for pattern in policy.content_patterns_config:
            match = pattern.search(text)
            if match:
                violations.append(
                    Violation(
                        "content_configuration_secret",
                        relative,
                        f"configuration file appears to carry a connection string or password (/{pattern.pattern}/)",
                    )
                )
    return violations


def _scan_external_assets(text: str, relative: str, policy: Policy) -> list[Violation]:
    violations: list[Violation] = []
    for pattern in policy.external_asset_patterns:
        if pattern.search(text):
            violations.append(
                Violation(
                    "content_external_asset",
                    relative,
                    "page references a remote asset; Vendor UI must serve local assets only",
                )
            )
    return violations


def _scan_private_key_markers(data: bytes, relative: str, policy: Policy) -> list[Violation]:
    """Private-key markers are ASCII, so they are searched in every file, binary or not."""
    text = data.decode("latin-1")
    for pattern in policy.content_patterns_all_text[:3]:
        if pattern.search(text):
            return [
                Violation("content_private_key", relative, "private-key/certificate marker found in file content")
            ]
    return []


def _scan_binary_file(path: Path, relative: str, policy: Policy) -> list[Violation]:
    try:
        data = path.read_bytes()
    except OSError as error:
        return [Violation("io_error", relative, f"cannot read file: {error}")]
    return _scan_private_key_markers(data, relative, policy)


def _scan_file(path: Path, relative: str, policy: Policy) -> list[Violation]:
    try:
        data = path.read_bytes()
    except OSError as error:
        return [Violation("io_error", relative, f"cannot read file: {error}")]

    violations = _scan_private_key_markers(data, relative, policy)
    if len(data) > policy.max_text_scan_bytes:
        return violations

    try:
        text = data.decode("utf-8")
    except UnicodeDecodeError:
        return violations

    violations.extend(_scan_text(text, policy, relative))
    if relative.lower().endswith(".html"):
        violations.extend(_scan_external_assets(text, relative, policy))
    return violations


def check_artifact(artifact_root: Path, policy: Policy) -> tuple[list[Violation], list[Path]]:
    """Runs every check. Returns the violations and the collected file list."""
    violations: list[Violation] = []
    files = collect_files(artifact_root)
    relative_files = [_relative(path, artifact_root) for path in files]
    relative_lower = {name.lower() for name in relative_files}

    # 1) Required files and patterns.
    for required in policy.required_files:
        if required.lower() not in relative_lower:
            violations.append(Violation("missing_required_file", required, "required file is absent from the package"))
    for pattern in policy.required_patterns:
        if not any(fnmatch.fnmatchcase(name, pattern) for name in relative_files):
            violations.append(
                Violation("missing_required_pattern", pattern, "no file in the package matches this required pattern")
            )

    # 2) Deny rules (paths, names, extensions) -- evaluated before any allow rule.
    for path, relative in zip(files, relative_files, strict=True):
        segment = _is_denied_segment(relative, policy)
        if segment is not None:
            violations.append(
                Violation("denied_path_segment", relative, f"development directory '{segment}' must not be shipped")
            )
            continue
        if path.name.lower() in policy.denied_file_names:
            violations.append(Violation("denied_file_name", relative, "this file name is never part of the package"))
            continue
        suffix = path.suffix.lower()
        if suffix in policy.denied_extensions:
            violations.append(Violation("denied_extension", relative, f"extension '{suffix}' must not be shipped"))
            continue
        if suffix in SCRIPT_EXTENSIONS and relative.lower() not in policy.allowed_deploy_scripts:
            violations.append(
                Violation(
                    "unlisted_script",
                    relative,
                    "only the deployment scripts named in allowedDeployScripts may ship; "
                    "a renamed or injected script is rejected",
                )
            )
            continue
        if relative.lower().endswith(".json") and not any(
            relative.lower().endswith(allowed) for allowed in policy.allowed_json_suffixes
        ):
            violations.append(
                Violation(
                    "denied_json_file",
                    relative,
                    "only dependency/runtime JSON files are allowed; configuration JSON must never ship",
                )
            )

    # 3) Dependency manifest: the single source of truth for assemblies.
    deps_path = artifact_root / DEPENDENCY_MANIFEST_NAME
    asset_names: set[str] = set()
    library_names: set[str] = set()
    if deps_path.is_file():
        try:
            asset_names, library_names = _deps_asset_names(deps_path)
        except (ValueError, json.JSONDecodeError) as error:
            violations.append(
                Violation("dependency_manifest_invalid", DEPENDENCY_MANIFEST_NAME, f"cannot be parsed: {error}")
            )
    for library in sorted(library_names):
        if _deny_assembly(library, policy) is not None:
            violations.append(
                Violation(
                    "denied_dependency",
                    DEPENDENCY_MANIFEST_NAME,
                    f"dependency '{library}' is not allowed in the Vendor package",
                )
            )
        elif not _allow_assembly(library, policy):
            violations.append(
                Violation(
                    "unlisted_dependency",
                    DEPENDENCY_MANIFEST_NAME,
                    f"dependency '{library}' is not in the Vendor allow-list; add it deliberately to the policy or remove it",
                )
            )

    # 4) Binaries: named allow-list, deny list, and deps.json accounting.
    for path, relative in zip(files, relative_files, strict=True):
        suffix = path.suffix.lower()
        if suffix == ".dll":
            name = _assembly_name(path)
            denial = _deny_assembly(name, policy)
            if denial is not None:
                violations.append(Violation("denied_assembly", relative, denial))
            elif not _allow_assembly(name, policy):
                violations.append(
                    Violation(
                        "unlisted_assembly",
                        relative,
                        f"assembly '{name}' is not in the Vendor allow-list; add it deliberately to the policy",
                    )
                )
            if path.name.lower() not in asset_names:
                violations.append(
                    Violation(
                        "unaccounted_assembly",
                        relative,
                        "file is not referenced by Faranou.Vendor.Host.deps.json; a renamed or injected binary is rejected",
                    )
                )
        elif suffix == ".exe":
            if path.name.lower() not in policy.allowed_executables:
                violations.append(
                    Violation(
                        "denied_executable",
                        relative,
                        "only the Vendor host apphost may be shipped as an executable",
                    )
                )

    # 5) Content: private keys, secrets, external assets.
    for path, relative in zip(files, relative_files, strict=True):
        if path.suffix.lower() in {".dll", ".exe"}:
            violations.extend(_scan_binary_file(path, relative, policy))
        else:
            violations.extend(_scan_file(path, relative, policy))

    return violations, files


def build_inventory(artifact_root: Path, files: Sequence[Path], runtime_identifier: str) -> dict:
    entries = []
    for path in files:
        digest = hashlib.sha256()
        with path.open("rb") as handle:
            for chunk in iter(lambda: handle.read(1024 * 1024), b""):
                digest.update(chunk)
        entries.append(
            {
                "path": _relative(path, artifact_root),
                "size": path.stat().st_size,
                "sha256": digest.hexdigest(),
            }
        )
    return {
        "schemaVersion": 1,
        "runtimeIdentifier": runtime_identifier,
        "fileCount": len(entries),
        "totalBytes": sum(entry["size"] for entry in entries),
        "files": entries,
    }


def write_inventory(path: Path, inventory: dict) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(inventory, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")


def compare_inventory(expected_path: Path, actual: dict) -> list[Violation]:
    """Compares a shipped inventory with the current bytes. Any drift is a violation."""
    try:
        expected = json.loads(expected_path.read_text(encoding="utf-8"))
    except (OSError, json.JSONDecodeError) as error:
        return [Violation("inventory_unreadable", expected_path.name, f"cannot be read: {error}")]

    violations: list[Violation] = []
    expected_files = {entry["path"]: entry for entry in expected.get("files", []) if isinstance(entry, dict)}
    actual_files = {entry["path"]: entry for entry in actual["files"]}
    for missing in sorted(set(expected_files) - set(actual_files)):
        violations.append(Violation("inventory_missing_file", missing, "file recorded in the inventory is absent"))
    for extra in sorted(set(actual_files) - set(expected_files)):
        violations.append(Violation("inventory_extra_file", extra, "file is present but not recorded in the inventory"))
    for name in sorted(set(expected_files) & set(actual_files)):
        if expected_files[name].get("sha256") != actual_files[name]["sha256"]:
            violations.append(Violation("inventory_hash_mismatch", name, "file content differs from the inventory"))
    return violations


def verify(
    artifact_root: Path,
    policy: Policy,
    inventory_path: Path | None = None,
    expected_inventory: Path | None = None,
) -> tuple[list[Violation], dict | None]:
    if not artifact_root.is_dir():
        return [Violation("artifact_missing", str(artifact_root), "artifact directory does not exist")], None

    violations, files = check_artifact(artifact_root, policy)
    if not files:
        violations.append(Violation("artifact_empty", str(artifact_root), "artifact directory contains no files"))

    inventory = build_inventory(artifact_root, files, policy.runtime_identifier) if files else None
    if inventory is not None and inventory_path is not None:
        write_inventory(inventory_path, inventory)
    if inventory is not None and expected_inventory is not None:
        violations.extend(compare_inventory(expected_inventory, inventory))
    return violations, inventory


def _parse_arguments(argv: Iterable[str]) -> argparse.Namespace:
    parser = argparse.ArgumentParser(
        description="Verify the Vendor Windows publish artifact against the Vendor publish policy.",
    )
    parser.add_argument("--artifact", required=True, type=Path, help="published artifact directory")
    parser.add_argument(
        "--policy",
        type=Path,
        default=None,
        help=f"policy file (default: {DEFAULT_POLICY_NAME} next to this script)",
    )
    parser.add_argument("--write-inventory", type=Path, default=None, help="write a hash inventory for release evidence")
    parser.add_argument("--expect-inventory", type=Path, default=None, help="compare against a shipped inventory")
    parser.add_argument("--quiet", action="store_true", help="print only violations")
    return parser.parse_args(list(argv))


def main(argv: Iterable[str] | None = None) -> int:
    arguments = _parse_arguments(sys.argv[1:] if argv is None else argv)
    policy_path = arguments.policy or Path(__file__).resolve().parent / DEFAULT_POLICY_NAME

    try:
        policy = load_policy(policy_path)
    except ValueError as error:
        print(f"vendor-publish-guard: {error}", file=sys.stderr)
        return EXIT_USAGE

    try:
        violations, inventory = verify(
            arguments.artifact.resolve(),
            policy,
            inventory_path=arguments.write_inventory,
            expected_inventory=arguments.expect_inventory,
        )
    except ValueError as error:
        print(f"vendor-publish-guard: {error}", file=sys.stderr)
        return EXIT_USAGE
    except OSError as error:
        print(f"vendor-publish-guard: I/O error: {error}", file=sys.stderr)
        return EXIT_USAGE

    if violations:
        print(f"vendor-publish-guard: REJECTED ({len(violations)} violation(s))", file=sys.stderr)
        for violation in violations:
            print(f"  {violation.render()}", file=sys.stderr)
        if inventory is not None:
            print("  Full file inventory of the rejected artifact:", file=sys.stderr)
            for entry in inventory["files"]:
                print(f"    {entry['size']:>10}  {entry['path']}", file=sys.stderr)
        print(
            "  Fix the package or extend the policy deliberately (Vendor/deploy/windows/vendor-publish-policy.json); "
            "never weaken the guard to get a green build.",
            file=sys.stderr,
        )
        return EXIT_VIOLATION

    if not arguments.quiet:
        assert inventory is not None
        print(
            "vendor-publish-guard: ACCEPTED "
            f"({inventory['fileCount']} files, {inventory['totalBytes']} bytes, runtime {policy.runtime_identifier})"
        )
        if arguments.write_inventory is not None:
            print(f"vendor-publish-guard: inventory written to {arguments.write_inventory}")
        if arguments.expect_inventory is not None:
            print(f"vendor-publish-guard: package matches the shipped inventory {arguments.expect_inventory}")
    return EXIT_OK


if __name__ == "__main__":
    sys.exit(main())
