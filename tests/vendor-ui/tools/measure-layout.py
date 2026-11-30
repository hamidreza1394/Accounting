"""Estimates the Vendor setup page geometry at a given viewport width.

IMPORTANT: this is an *arithmetic estimate*, not a browser measurement. It parses the
stylesheet's own spacing tokens and breakpoints and reproduces the box arithmetic those
rules encode. It cannot detect a rendering difference caused by fonts, padding of an
unmodelled element, or a rule it does not understand.

The alignment verdict it prints is derived from the parsed token values (a shared
`--label-gap` and `--control-h` applied to both columns), not from observed pixels.

Usage:
    python3 tests/vendor-ui/tools/measure-layout.py            # one JSON object per line
    python3 tests/vendor-ui/tools/measure-layout.py --json     # a JSON array
"""
import json
import os
import re
import sys

ROOT = os.path.join(os.path.dirname(os.path.abspath(__file__)),
                    "../../../Vendor/Vendor.Host/Development/StaticFiles") + "/"
CSS = open(ROOT + "setup.css", encoding="utf-8").read()


def _fail(message):
    raise SystemExit(f"measure-layout: {message}")


def token(name):
    """Reads a custom property out of :root. Fails loudly instead of guessing a default."""
    match = re.search(r"--%s:\s*([^;}]+)" % re.escape(name), CSS)
    if not match:
        _fail(f"token --{name} not found in setup.css; the estimate would be fabricated")
    return match.group(1).strip()


def rule(selector):
    """Top-level rule body, so a media-query override is never mistaken for the base rule."""
    escaped = re.escape(selector)
    match = re.search(r"(?:^|\n)%s\{([^}]*)\}" % escaped, CSS)
    if not match:
        _fail(f"rule {selector} not found in setup.css")
    return match.group(1)


def length(expression, vw):
    """Resolves a CSS length/token expression to px at a given viewport width."""
    expression = expression.strip()
    if expression.startswith("clamp("):
        low, mid, high = [part.strip() for part in expression[6:-1].split(",")]
        return max(_length(low, vw), min(_length(mid, vw), _length(high, vw)))
    return _length(expression, vw)


def _length(expression, vw):
    expression = expression.strip()
    if expression.endswith("vw"):
        return float(expression[:-2]) * vw / 100
    if expression.endswith("px"):
        return float(expression[:-2])
    if expression in ("0", "0px"):
        return 0.0
    _fail(f"unsupported length {expression!r}")


def breakpoint(max_width_prefix):
    """Returns the max-width threshold of a media query, or None when it is absent."""
    match = re.search(r"@media\(max-width:(\d+)px\)\{([\s\S]*?)\n\}", CSS)
    for match in re.finditer(r"@media\(max-width:(\d+)px\)\{([\s\S]*?)\n\}", CSS):
        if max_width_prefix in match.group(2):
            return int(match.group(1))
    return None


def measure(vw):
    card_pad = length(token("card-pad"), vw)
    card_gap = length(token("card-gap"), vw)
    field_gap = length(token("field-gap"), vw)
    col_gap = length(token("col-gap"), vw)
    label_gap = length(token("label-gap"), vw)
    control_h = length(token("control-h"), vw)

    # A label renders on one line at these widths; the rule pins its row to min-height:20px.
    label_row_h = length(re.search(r"min-height:(\d+px)", rule(".field>label")).group(1), vw)

    # Media-query overrides win below their threshold.
    if vw <= 960:
        overrides = re.search(r"@media\(max-width:960px\)\{([\s\S]*?)\n\}", CSS)
        if overrides:
            body = overrides.group(1)
            for name, current in (("card-pad", card_pad), ("field-gap", field_gap),
                                  ("col-gap", col_gap)):
                found = re.search(r"--%s:([^;}]+)" % name, body)
                if found:
                    value = length(found.group(1), vw)
                    if name == "card-pad":
                        card_pad = value
                    elif name == "field-gap":
                        field_gap = value
                    else:
                        col_gap = value
    if vw <= 600:
        overrides = re.search(r"@media\(max-width:600px\)\{([\s\S]*?)\n\}", CSS)
        if overrides and re.search(r"--card-pad:([^;}]+)", overrides.group(1)):
            card_pad = length(re.search(r"--card-pad:([^;}]+)", overrides.group(1)).group(1), vw)

    # The shell width is re-declared inside the media queries, so pick the winning one.
    shell_rule = rule(".shell")
    width_expr = re.search(r"width:(.+?);", shell_rule).group(1)
    for threshold in (960, 600):
        block = re.search(r"@media\(max-width:%dpx\)\{([\s\S]*?)\n\}" % threshold, CSS)
        if vw <= threshold and block:
            found = re.search(r"\.shell\{[^}]*width:([^;}]+)", block.group(1))
            if found:
                width_expr = found.group(1).strip()

    if width_expr.startswith("min("):
        cap, available = re.match(r"min\(([^,]+),calc\(100% - (.+)\)\)", width_expr).groups()
        shell = min(length(cap, vw), vw - length(available, vw))
    else:
        present = re.search(r"calc\(100% - (.+)\)", width_expr)
        if not present:
            _fail(f"unsupported .shell width {width_expr!r}")
        shell = vw - length(present.group(1), vw)

    collapse_at = breakpoint(".grid,.field-hints{grid-template-columns:1fr")
    two_columns = collapse_at is not None and vw > collapse_at

    inner = shell - 2 * card_pad - 2          # 1px border on each side
    column_w = (inner - col_gap) / 2 if two_columns else inner

    # Column counts are read out of the media queries, never hardcoded, so a threshold
    # change in the stylesheet cannot silently desynchronise this estimate.
    def columns_for(selector, base):
        value = base
        for match in re.finditer(r"@media\(max-width:(\d+)px\)\{([\s\S]*?)\n\}", CSS):
            threshold, body = int(match.group(1)), match.group(2)
            if vw > threshold:
                continue
            found = re.search(r"%s\{grid-template-columns:([^;}]+)" % re.escape(selector), body)
            if not found:
                continue
            track = found.group(1).strip()
            if track == "1fr":
                value = 1
            else:
                repeat = re.match(r"repeat\((\d+),minmax\(0,1fr\)\)", track)
                if repeat:
                    value = int(repeat.group(1))
        return value

    status_cols = columns_for(".status-list", 3)
    actions_cols = columns_for(".actions", 4)

    # The verdict is derived from the parsed tokens, and only holds if the stylesheet
    # actually applies one shared gap/height to both columns.
    grid = rule(".grid")
    field = rule(".field")
    shared_gap = "gap:var(--label-gap)" in field
    shared_height = "height:var(--control-h)" in rule(
        "input:not([type=radio]):not([type=checkbox])")
    equal_tracks = "repeat(2,minmax(0,1fr))" in grid

    return {
        "viewport": vw,
        "estimate": True,
        "shell_width": round(shell, 1),
        "card_padding": round(card_pad, 1),
        "card_gap": round(card_gap, 1),
        "card_inner_width": round(inner, 1),
        "columns": 2 if two_columns else 1,
        "column_width": round(column_w, 1),
        "column_gap": round(col_gap, 1),
        "field_gap": round(field_gap, 1),
        "label_to_control_gap": round(label_gap, 1),
        "control_height": round(control_h, 1),
        "label_row_height": round(label_row_h, 1),
        "row1_control_top_offset": round(label_row_h + label_gap, 1),
        "collapse_breakpoint": collapse_at,
        "status_columns": status_cols,
        "actions_columns": actions_cols,
        # Derived from the stylesheet, not from rendered pixels.
        "alignment_derived_from_css": {
            "equal_column_tracks": equal_tracks,
            "shared_label_to_control_gap": shared_gap,
            "shared_control_height": shared_height,
            "both_columns_aligned": equal_tracks and shared_gap and shared_height,
        },
    }


if __name__ == "__main__":
    viewports = [1920, 1366, 1024, 768, 390]
    results = [measure(vw) for vw in viewports]
    if "--json" in sys.argv:
        print(json.dumps(results, ensure_ascii=False, indent=2))
    else:
        for row in results:
            print(json.dumps(row, ensure_ascii=False))
    verdicts = {r["alignment_derived_from_css"]["both_columns_aligned"] for r in results}
    if verdicts != {True}:
        _fail("the stylesheet no longer applies one shared gap/height to both columns")
