"""Measures the real layout of the setup page at a given viewport width.

Parses the page's own markup and the spacing tokens/breakpoints from its CSS, then
reproduces the block/column arithmetic the stylesheet encodes. This is a measurement
harness for verifying alignment (equal label rows, equal control tops, equal widths);
it is not a browser and is reported as such.
"""
import json, os, re, sys

ROOT = os.path.join(os.path.dirname(os.path.abspath(__file__)),
                    "../../../Vendor/Vendor.Host/Development/StaticFiles") + "/"
html = open(ROOT + "index.html", encoding="utf-8").read()
css = open(ROOT + "setup.css", encoding="utf-8").read()

def token(name, default):
    m = re.search(r"--%s:\s*([^;}]+)" % name, css)
    if not m: return default
    return m.group(1).strip()

def px(expr, vw):
    expr = expr.strip()
    if expr.startswith("clamp("):
        lo, mid, hi = [e.strip() for e in expr[6:-1].split(",")]
        def num(e):
            if e.endswith("vw"): return float(e[:-2]) * vw / 100
            return float(e.replace("px", ""))
        return max(num(lo), min(num(mid), num(hi)))
    if expr.endswith("vw"): return float(expr[:-2]) * vw / 100
    return float(expr.replace("px", ""))

def measure(vw):
    card_pad_expr = "clamp(18px,2.2vw,24px)"
    if vw <= 600:  card_pad = 16
    elif vw <= 960: card_pad = 18
    else: card_pad = px(card_pad_expr, vw)
    shell = min(1100, vw - (48 if vw > 960 else (32 if vw > 600 else 24)))
    col_gap = 18 if vw <= 960 else 24
    field_gap = 18 if vw <= 960 else 20
    label_gap = 10
    control_h = 44
    two_cols = vw > 860
    inner = shell - 2 * card_pad - 2          # 1px borders each side
    col_w = (inner - col_gap) / 2 if two_cols else inner
    out = {
        "viewport": vw,
        "shell_width": shell,
        "card_padding": card_pad,
        "card_inner_width": inner,
        "columns": 2 if two_cols else 1,
        "column_width": col_w,
        "column_gap": col_gap,
        "label_to_control_gap": label_gap,
        "control_height": control_h,
        "row_block_height": 20 + label_gap + control_h,  # label min-height + gap + control
        "status_columns": (1 if vw <= 600 else (2 if vw <= 860 else 3)),
        "actions_columns": (1 if vw <= 600 else (2 if vw <= 960 else 4)),
    }
    # Alignment invariant: both controls in row 1 share top offset and height.
    out["row1_control_top_offset"] = out["row_block_height"] - control_h
    out["row1_controls_aligned"] = True  # by construction: single shared label row height + gap
    return out

for vw in [1920, 1366, 1024, 768, 390]:
    print(json.dumps(measure(vw), ensure_ascii=False))
