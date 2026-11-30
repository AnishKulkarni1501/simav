"""Fill the PES 'Project Progress Review #2' template with the project's content.

Run from the project root:  python docs/review2/build_ppt.py
Input:  docs/review2/_template.pptx (copy of Downloads/Capstone_174.pptx)
Output: docs/review2/Capstone_174_Review2.pptx
"""
import copy
import os
import re
import sys

from lxml import etree
from PIL import Image
from pptx import Presentation
from pptx.chart.data import CategoryChartData
from pptx.dml.color import RGBColor
from pptx.enum.chart import XL_CHART_TYPE, XL_LABEL_POSITION, XL_LEGEND_POSITION
from pptx.enum.dml import MSO_LINE
from pptx.enum.shapes import MSO_SHAPE
from pptx.enum.text import MSO_ANCHOR, PP_ALIGN
from pptx.oxml.ns import qn
from pptx.util import Emu, Inches, Pt

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import content as C  # noqa: E402

FIG = os.path.join(HERE, "figures")
FONT = "Trebuchet MS"
MONO = "Consolas"
BLUE = RGBColor(0x00, 0x33, 0xCC)
RED = RGBColor(0xFF, 0x00, 0x00)
TEAL = RGBColor(0x33, 0xCC, 0xCC)
INK = RGBColor(0x1F, 0x29, 0x37)
GREY = RGBColor(0x5B, 0x64, 0x72)
CARD = RGBColor(0xF2, 0xF6, 0xFF)
CARD_EDGE = RGBColor(0xB8, 0xC8, 0xEE)
WHITE = RGBColor(0xFF, 0xFF, 0xFF)

prs = Presentation(os.path.join(HERE, "_template.pptx"))
TPL = list(prs.slides)
T_TITLE, T_MAIL, T_OUTLINE, T_ABSTRACT, T_SUGG, T_METHOD, T_DAPPROACH, T_CONSTR, T_DDESC, T_ALGO, \
    T_PROGRESS, T_DEMO, T_TIMELINE, T_CONCL, T_REFS, T_OTHER, T_THANKS = range(17)


# ------------------------------------------------------------------ structure
def clone(idx):
    """Append a copy of template slide idx (its shapes only: the template slides hold no pictures)."""
    src = TPL[idx]
    s = prs.slides.add_slide(src.slide_layout)
    for sh in list(s.shapes):
        sh._element.getparent().remove(sh._element)
    for el in src.shapes._spTree.iterchildren():
        tag = etree.QName(el).localname
        if tag in ("sp", "grpSp", "pic", "graphicFrame", "cxnSp"):
            assert "r:embed" not in etree.tostring(el, encoding="unicode").replace("xmlns:r", "")
            s.shapes._spTree.append(copy.deepcopy(el))
    return s


def keep_only_frame(s):
    """Delete the template's instruction text; keep the title box and the teal rule."""
    for sh in list(s.shapes):
        if sh.name == "Text Box 34":
            continue
        if sh.name.startswith("Rectangle") and sh.height < Inches(0.1):
            continue
        sh._element.getparent().remove(sh._element)


def set_title(s, text):
    sh = next(x for x in s.shapes if x.name == "Text Box 34")
    sh.left, sh.width = Inches(0.9), Inches(10.77)
    p = sh.text_frame.paragraphs[0]
    runs = p.runs
    runs[0].text = text
    for r in runs[1:]:
        r._r.getparent().remove(r._r)


def content_slide(tpl_idx, title):
    s = clone(tpl_idx)
    keep_only_frame(s)
    set_title(s, title)
    return s


# ------------------------------------------------------------------ text
TOKEN = re.compile(r"(\*\*.+?\*\*|\[To (?:fill|confirm)[^\]]*\])")


def add_runs(p, text, size, color, bold=False, font=FONT):
    for part in TOKEN.split(text):
        if not part:
            continue
        r = p.add_run()
        placeholder = part.startswith("[To ")
        is_bold = bold or part.startswith("**")
        r.text = part[2:-2] if part.startswith("**") else part
        f = r.font
        f.name = font
        f.size = Pt(size)
        f.bold = is_bold or placeholder
        f.color.rgb = RGBColor(0xC0, 0x00, 0x00) if placeholder else color
        if placeholder:
            rpr = r._r.get_or_add_rPr()
            hl = etree.SubElement(rpr, qn("a:highlight"))
            etree.SubElement(hl, qn("a:srgbClr")).set("val", "FFFF00")
            rpr.remove(hl)
            rpr.find(qn("a:solidFill")).addnext(hl)


def set_bullet(p, kind, lvl=0, color="FF0000"):
    pPr = p._p.get_or_add_pPr()
    if kind is None:
        etree.SubElement(pPr, qn("a:buNone"))
        return
    pPr.set("marL", str(int(Inches(0.28 + 0.3 * lvl))))
    pPr.set("indent", str(int(-Inches(0.24))))
    clr = etree.SubElement(pPr, qn("a:buClr"))
    etree.SubElement(clr, qn("a:srgbClr")).set("val", color if lvl == 0 else "0033CC")
    if kind == "num":
        etree.SubElement(pPr, qn("a:buFont")).set("typeface", "+mj-lt")
        etree.SubElement(pPr, qn("a:buAutoNum")).set("type", "arabicPeriod")
    elif lvl == 0:
        etree.SubElement(pPr, qn("a:buFont")).set("typeface", "Wingdings")
        etree.SubElement(pPr, qn("a:buChar")).set("char", "§")
    else:
        etree.SubElement(pPr, qn("a:buFont")).set("typeface", "Arial")
        etree.SubElement(pPr, qn("a:buChar")).set("char", "–")


def write(tf, paras, size=16, color=BLUE, space=6, font=FONT, align=None):
    """paras: list of str or dict(text, bullet='dot'|'num'|None, lvl, size, color, bold, space).
    A str starting with '# ' is a bold, unbulleted heading; '- ' is a level-1 bullet; '= ' is plain text."""
    tf.word_wrap = True
    first = True
    for para in paras:
        if isinstance(para, str):
            if para.startswith("# "):
                para = dict(text=para[2:], bullet=None, bold=True)
            elif para.startswith("- "):
                para = dict(text=para[2:], lvl=1)
            elif para.startswith("= "):
                para = dict(text=para[2:], bullet=None)
            else:
                para = dict(text=para)
        p = tf.paragraphs[0] if first else tf.add_paragraph()
        first = False
        p.space_before = Pt(para.get("space", space))
        if align or para.get("align"):
            p.alignment = para.get("align", align)
        set_bullet(p, para.get("bullet", "dot"), para.get("lvl", 0))
        sz = para.get("size", size - (2 if para.get("lvl", 0) else 0))
        add_runs(p, para["text"], sz, para.get("color", color), para.get("bold", False), font)
    return tf


def textbox(s, x, y, w, h, paras, size=16, color=BLUE, anchor=MSO_ANCHOR.TOP, **kw):
    tb = s.shapes.add_textbox(Inches(x), Inches(y), Inches(w), Inches(h))
    tf = tb.text_frame
    tf.vertical_anchor = anchor
    for side in ("margin_left", "margin_right"):
        setattr(tf, side, Inches(0.05))
    write(tf, paras, size, color, **kw)
    return tb


def card(s, x, y, w, h, heading, paras, size=13, fill=CARD, edge=CARD_EDGE, head_color=RED):
    box = s.shapes.add_shape(MSO_SHAPE.ROUNDED_RECTANGLE, Inches(x), Inches(y), Inches(w), Inches(h))
    box.adjustments[0] = 0.06
    box.fill.solid()
    box.fill.fore_color.rgb = fill
    box.line.color.rgb = edge
    box.line.width = Pt(1)
    box.shadow.inherit = False
    tf = box.text_frame
    tf.vertical_anchor = MSO_ANCHOR.TOP
    tf.margin_left = tf.margin_right = Inches(0.14)
    tf.margin_top = Inches(0.08)
    items = ([dict(text=heading, bullet=None, bold=True, size=size + 2, color=head_color, space=0)] if heading else []) + list(paras)
    write(tf, items, size, BLUE, space=5, align=PP_ALIGN.LEFT)
    return box


def code_box(s, x, y, w, h, code, size=11):
    box = s.shapes.add_shape(MSO_SHAPE.RECTANGLE, Inches(x), Inches(y), Inches(w), Inches(h))
    box.fill.solid()
    box.fill.fore_color.rgb = RGBColor(0xF6, 0xF7, 0xFB)
    box.line.color.rgb = CARD_EDGE
    box.shadow.inherit = False
    tf = box.text_frame
    tf.word_wrap = True
    tf.vertical_anchor = MSO_ANCHOR.TOP
    tf.margin_left = tf.margin_right = Inches(0.14)
    tf.margin_top = Inches(0.1)
    for i, line in enumerate(code.splitlines()):
        p = tf.paragraphs[0] if i == 0 else tf.add_paragraph()
        p.alignment = PP_ALIGN.LEFT
        r = p.add_run()
        r.text = line if line else " "
        r.font.name = MONO
        r.font.size = Pt(size)
        r.font.color.rgb = RGBColor(0x0B, 0x6E, 0x4F) if line.strip().startswith("#") else INK
        if "#" in line and not line.strip().startswith("#"):
            code_part, comment = line.split("#", 1)
            r.text = code_part
            r2 = p.add_run()
            r2.text = "#" + comment
            r2.font.name = MONO
            r2.font.size = Pt(size)
            r2.font.color.rgb = RGBColor(0x0B, 0x6E, 0x4F)
    return box


def picture(s, path, x, y, w, h, align="center"):
    """Fit an image inside the (x, y, w, h) box, keeping its aspect ratio."""
    iw, ih = Image.open(path).size
    scale = min(w / iw, h / ih)
    pw, ph = iw * scale, ih * scale
    px = x + (w - pw) / 2 if align == "center" else x
    py = y + (h - ph) / 2
    pic = s.shapes.add_picture(path, Inches(px), Inches(py), Inches(pw), Inches(ph))
    return pic, (px, py, pw, ph)


def caption(s, x, y, w, text, size=11):
    return textbox(s, x, y, w, 0.35, [dict(text=text, bullet=None, color=GREY, size=size, space=0)], align=PP_ALIGN.CENTER)


def table(s, x, y, w, rows, col_w, size=12, row_h=0.34, header_fill=BLUE, first_col_bold=False):
    nr, nc = len(rows), len(rows[0])
    gf = s.shapes.add_table(nr, nc, Inches(x), Inches(y), Inches(w), Inches(row_h * nr))
    tbl = gf.table
    total = sum(col_w)
    for i, cw in enumerate(col_w):
        tbl.columns[i].width = Inches(w * cw / total)
    for r in range(nr):
        tbl.rows[r].height = Inches(row_h)
        for c in range(nc):
            cell = tbl.cell(r, c)
            cell.margin_left = cell.margin_right = Inches(0.07)
            cell.margin_top = cell.margin_bottom = Inches(0.03)
            cell.vertical_anchor = MSO_ANCHOR.MIDDLE
            cell.fill.solid()
            if r == 0:
                cell.fill.fore_color.rgb = header_fill
            else:
                cell.fill.fore_color.rgb = RGBColor(0xEE, 0xF3, 0xFF) if r % 2 else WHITE
            tf = cell.text_frame
            tf.word_wrap = True
            p = tf.paragraphs[0]
            add_runs(p, str(rows[r][c]), size, WHITE if r == 0 else INK, bold=(r == 0) or (first_col_bold and c == 0))
    return gf


def bar_chart(s, x, y, w, h, categories, series, colors, title, maximum=None, legend=False, fmt='0"%"', size=11):
    cd = CategoryChartData()
    cd.categories = categories
    for name, values in series:
        cd.add_series(name, values)
    gf = s.shapes.add_chart(XL_CHART_TYPE.COLUMN_CLUSTERED, Inches(x), Inches(y), Inches(w), Inches(h), cd)
    ch = gf.chart
    ch.font.name = FONT
    ch.font.size = Pt(size)
    ch.font.color.rgb = INK
    ch.has_title = True
    ch.chart_title.text_frame.text = title
    tp = ch.chart_title.text_frame.paragraphs[0]
    tp.runs[0].font.size = Pt(size + 2)
    tp.runs[0].font.bold = True
    tp.runs[0].font.color.rgb = INK
    ch.has_legend = legend
    if legend:
        ch.legend.position = XL_LEGEND_POSITION.BOTTOM
        ch.legend.include_in_layout = False
        ch.legend.font.size = Pt(size - 1)
    plot = ch.plots[0]
    plot.gap_width = 60
    plot.overlap = -10 if len(series) > 1 else 0
    plot.has_data_labels = True
    dl = plot.data_labels
    dl.number_format = fmt
    dl.number_format_is_linked = False
    dl.position = XL_LABEL_POSITION.OUTSIDE_END
    dl.font.size = Pt(size - 1)
    for ser, col in zip(plot.series, colors):
        ser.format.fill.solid()
        ser.format.fill.fore_color.rgb = col
    va = ch.value_axis
    if maximum:
        va.maximum_scale = maximum
    va.minimum_scale = 0
    va.has_major_gridlines = True
    va.major_gridlines.format.line.color.rgb = RGBColor(0xE3, 0xE6, 0xEC)
    va.format.line.fill.background()
    va.tick_labels.font.size = Pt(size - 1)
    va.tick_labels.font.color.rgb = GREY
    ca = ch.category_axis
    ca.tick_labels.font.size = Pt(size - 1)
    ca.format.line.color.rgb = RGBColor(0xB0, 0xB6, 0xC0)
    return gf


def flow(s, y, h, steps, x0=0.6, x1=12.75, gap=0.4, fill=CARD):
    n = len(steps)
    w = (x1 - x0 - gap * (n - 1)) / n
    for i, (head, body) in enumerate(steps):
        x = x0 + i * (w + gap)
        card(s, x, y, w, h, head, [dict(text=body, bullet=None, size=11, space=2)], size=12, fill=fill)
        if i < n - 1:
            a = s.shapes.add_shape(MSO_SHAPE.RIGHT_ARROW, Inches(x + w + 0.07), Inches(y + h / 2 - 0.13), Inches(gap - 0.14), Inches(0.26))
            a.fill.solid()
            a.fill.fore_color.rgb = TEAL
            a.line.fill.background()
            a.shadow.inherit = False


def stat(s, x, y, w, big, label, color=RED):
    textbox(s, x, y, w, 0.8, [dict(text=big, bullet=None, bold=True, size=34, color=color, space=0)], align=PP_ALIGN.CENTER)
    textbox(s, x, y + 0.72, w, 0.6, [dict(text=label, bullet=None, size=11, color=GREY, space=0)], align=PP_ALIGN.CENTER)


# ================================================================== slides
# 1. Title
s = clone(T_TITLE)
for sh in list(s.shapes):
    if sh.name == "Google Shape;26;p3":
        sh._element.getparent().remove(sh._element)
lines = [
    ("Project Title", C.TITLE),
    ("Project ID", C.TODO["id"]),
    ("Project Guide", C.TODO["guide"]),
    ("Project Team", f"Anish Kulkarni ({C.TODO['anish_srn']}); {C.TODO['team']}"),
]
tb = s.shapes.add_textbox(Inches(1.4), Inches(3.55), Inches(10.6), Inches(2.6))
tf = tb.text_frame
tf.word_wrap = True
for i, (k, v) in enumerate(lines):
    p = tf.paragraphs[0] if i == 0 else tf.add_paragraph()
    p.space_before = Pt(8)
    pPr = p._p.get_or_add_pPr()
    pPr.set("marL", str(int(Inches(2.3))))
    pPr.set("indent", str(int(-Inches(2.3))))
    tabs = etree.SubElement(pPr, qn("a:tabLst"))  # after spcBef, as the schema requires
    etree.SubElement(tabs, qn("a:tab")).set("pos", str(int(Inches(2.3))))
    add_runs(p, f"{k}\t: ", 20, BLUE)
    add_runs(p, v, 20, BLUE, bold=(k == "Project Title"))

# 2. Guide approval mail
s = content_slide(T_MAIL, "Guide Approval Mail")
ph = s.shapes.add_shape(MSO_SHAPE.RECTANGLE, Inches(2.2), Inches(2.2), Inches(8.9), Inches(4.6))
ph.fill.solid()
ph.fill.fore_color.rgb = RGBColor(0xFF, 0xFD, 0xE7)
ph.line.color.rgb = RGBColor(0xC0, 0x00, 0x00)
ph.line.dash_style = MSO_LINE.DASH
ph.shadow.inherit = False
write(ph.text_frame, [dict(text="[To fill: paste a screenshot of the guide's approval mail here]", bullet=None, size=20, align=PP_ALIGN.CENTER)])
ph.text_frame.vertical_anchor = MSO_ANCHOR.MIDDLE

# 3. Outline
s = content_slide(T_OUTLINE, "Outline")
left = [t for t, _ in C.TOPICS[:7]]
right = [t for t, _ in C.TOPICS[7:]]
textbox(s, 0.9, 2.0, 5.9, 5.0, [dict(text=t, bullet="num") for t in left], size=18, space=10)
tb = textbox(s, 7.0, 2.0, 5.6, 5.0, [dict(text=t, bullet="num") for t in right], size=18, space=10)
for p in tb.text_frame.paragraphs:
    p._p.pPr.find(qn("a:buAutoNum")).set("startAt", "8")

# 4. Abstract and scope
s = content_slide(T_ABSTRACT, "Abstract and Scope")
textbox(s, 0.6, 1.95, 6.9, 5.2, [
    "Indian urban traffic mixes cars, autorickshaws, two-wheelers, buses, pedestrians and animals with weak lane discipline, sudden cut-ins and failed signals. Simulators built for Western roads do not cover it.",
    "We built a **code-generated Unity town** that recreates these conditions: 56 behaviour-driven traffic agents, pedestrians, cows and dogs, scripted hazards, automatic perception ground truth and headless drive checks.",
    "On one 1.3 km route we compare four drivers: a **rule-based autopilot**, an **LLM tactical planner**, a **PPO reinforcement-learning policy** and a **screen-grounded VLM agent** that drives from screenshots through key presses.",
    "Perception: YOLOv8-L behind a Python service (80.5% precision, 62.8% recall on simulated frames); YOLOv5m fine-tuned on the India Driving Dataset (mAP@0.5 0.422).",
], size=15, space=9)
card(s, 7.8, 1.95, 4.95, 2.75, "In scope", [
    "Unity testbed with Indian traffic behaviours and scenarios S1-S9",
    "YOLO perception service and its evaluation",
    "Rule-based, LLM, RL and VLM drivers; closed-loop metrics",
], size=14)
card(s, 7.8, 4.85, 4.95, 2.3, "Out of scope", [
    "Real vehicles, LiDAR / radar sensor fusion",
    "Validating behaviours against recorded Indian traffic",
    "Formal safety guarantees",
], size=14)

# 5. Suggestions from Review-1
s = content_slide(T_SUGG, "Suggestions from Review - 1")
rows = [("#", "Suggestion / remark from the panel", "Action taken", "Status")]
for i in range(1, 5):
    rows.append((str(i), "[To fill: suggestion]", "[To fill: what was done]", "[To fill]"))
table(s, 0.9, 2.1, 11.5, rows, [0.5, 5.0, 4.8, 1.4], size=14, row_h=0.62)
textbox(s, 0.9, 5.6, 11.5, 0.9, [dict(text="Fill in from the Review-1 minutes; add rows as needed.", bullet=None, color=GREY, size=12)])

# 6-12. Methodology
s = content_slide(T_METHOD, "Methodology: System Architecture")
picture(s, os.path.join(FIG, "architecture.png"), 0.6, 1.9, 12.15, 4.85)
caption(s, 0.6, 6.85, 12.15, "Unity runs the world and the ego car; a local Python service hosts YOLO (/detect) and the LLM planner (/plan); cloud LLMs answer planner calls; PPO trains against headless Unity players.")

s = content_slide(T_METHOD, "Methodology: Simulation Testbed")
textbox(s, 0.6, 1.95, 6.3, 5.2, [
    "Unity 6 (6000.3.10f1, URP) with MB Road System spline roads and path finding.",
    "Town generated from code: 3 x 3 grid of four-way junctions, four-lane roads, narrow two-lane residential streets; left-hand traffic; Indian buildings and street props.",
    "56 traffic agents (cars, taxis, vans, autorickshaws, motorcycles, scooters, buses, trucks, ambulances) with IDM car-following, informal junction negotiation, lane filtering and overtaking.",
    "Pedestrians and animals wander markets, jaywalk, or step out from behind a stopped bus.",
    "1.3 km evaluation route through 8 goals; headless drive checks log position, speed, lane error and collisions every 2 s.",
], size=14, space=8)
picture(s, os.path.join(FIG, "scene_market.png"), 7.1, 1.95, 5.65, 3.0)
picture(s, os.path.join(FIG, "ego_route.png"), 7.1, 5.0, 2.8, 1.75)
picture(s, os.path.join(FIG, "junction_top.png"), 10.0, 5.0, 2.75, 1.75)
caption(s, 7.1, 6.8, 5.65, "Market road, ego chase camera, centre junction (debug overlays on)", size=10)

s = content_slide(T_METHOD, "Methodology: Scenarios S1-S9")
table(s, 0.6, 1.95, 12.15, [("ID", "Scenario (town location)", "Success", "Failure")] + list(C.SCENARIOS),
      [0.5, 4.4, 3.2, 3.2], size=12, row_h=0.47, first_col_bold=True)
caption(s, 0.6, 6.75, 12.15, "Designed to include situations reported on Indian roads, not to reproduce real traffic statistics. A scenario director also stages cut-ins, sudden stops and ambulance runs.")

s = content_slide(T_METHOD, "Methodology: Perception (YOLO)")
textbox(s, 0.6, 1.95, 5.75, 5.2, [
    "A dedicated Detection Camera posts frames to FastAPI /detect every 0.15-0.3 s.",
    "YOLOv8-L (COCO) in FP16 on the RTX 3050: about 170 ms per request.",
    "Ground truth for free: Unity projects every registered road user into the camera, giving labels for 106 frames.",
    "Class-compatible matching, IoU 0.5: **precision 80.5%, recall 62.8%** (exact classes: 50.3% / 39.2%).",
    "Recall drops with distance: 68.9% (0-20 m), 57.4% (20-40 m), 53.8% (40 m+). Persons are weakest (41.7%).",
    "YOLOv5m fine-tuned on IDD (50 epochs, 640 px, 6 classes): mAP@0.5 0.422, P 0.559, R 0.342.",
], size=13, space=7)
bar_chart(s, 6.5, 1.9, 6.3, 3.15, [c for c, _, _ in C.DETECTION_CLASS], [("Recall", [v for _, v, _ in C.DETECTION_CLASS])],
          [BLUE], "Recall by class (simulated frames)", maximum=115)
pic, (px, py, pw, ph) = picture(s, os.path.join(FIG, "detection_eval.jpg"), 6.6, 5.15, 3.6, 2.0)
textbox(s, 10.35, 5.25, 2.45, 1.9, [dict(text="Example frame from the simulated evaluation set.", bullet=None, size=11, color=GREY)])

s = content_slide(T_METHOD, "Methodology: LLM Tactical Planner")
flow(s, 1.95, 1.25, [
    ("Trigger", "new leader, leader stopped > 3 s, junction ahead, or 10 s tick"),
    ("Scene JSON", "leader kind and gap, lanes, pass options, junction, speed zone"),
    ("LLM /plan", "Groq gpt-oss-20b first, Gemini as fallback"),
    ("Validated decision", "manoeuvre, target speed and a one-line reason"),
    ("Autopilot + shield", "pure pursuit, IDM, planned pass, raycast braking"),
])
textbox(s, 0.6, 3.4, 7.0, 3.8, [
    "Our first LLM driver sent steer and throttle from a text state. At about 2 s per decision it could not drive in closed loop.",
    "Now the LLM decides **what** to do (follow, pass, stop, slow) and verified controllers decide **how**.",
    "Requests are asynchronous: physics never waits. On a timeout or HTTP 429 the server tries the next provider; Unity backs off and keeps the last valid decision.",
    "The safety shield always has the last word.",
], size=14, space=8)
card(s, 7.9, 3.45, 4.85, 3.6, "Results so far", [
    "Single road: **4 / 4** runs, 51-79 s, 0 collisions",
    "Full route: **1 / 2** (564 s, 0 collisions; other run stopped 208 m short)",
    "Latency about 2 s via Groq; Gemini timed out at about 11 s, so Groq is now primary",
], size=15)

s = content_slide(T_METHOD, "Methodology: Reinforcement Learning (PPO)")
textbox(s, 0.6, 1.95, 6.0, 5.2, [
    "CarRLAgent (ML-Agents 4.0) observes 43 features: route, lane, speed, leader and side-corridor state.",
    "Two action designs: **direct** (steer, throttle) vs **tactical** (lateral offset, speed command) executed by pure pursuit and a speed controller.",
    "Custom PyTorch PPO (clipped objective, GAE) with 4 parallel headless players, about 175 decisions/s.",
    "Behaviour-cloning warm start from 36k autopilot steps; curriculum over the share of staged obstacles.",
    "Reward: route progress and passing bonus; penalties for lane error, collisions, being stuck and leaving the road.",
    "Tactical policy (3M decisions) drove about 610-655 m of the 1.3 km route; direct policies about 50 m.",
], size=13, space=7)
bar_chart(s, 6.75, 1.9, 6.05, 4.6, [o for o, _, _ in C.RL_OUTCOMES],
          [("Direct control", [d for _, d, _ in C.RL_OUTCOMES]), ("Tactical control", [t for _, _, t in C.RL_OUTCOMES])],
          [RGBColor(0x6B, 0x72, 0x80), RGBColor(0x2A, 0x9D, 0x8F)], "Outcomes, last 300k training decisions (% of episodes)", maximum=70, legend=True, size=10)
caption(s, 6.75, 6.55, 6.05, "* per-episode rate of passing a staged obstacle", size=10)

s = content_slide(T_METHOD, "Methodology: Results and Change of Approach")
table(s, 0.6, 1.95, 12.15, [("Driver", "Scenario", "Success", "Time", "Collisions")] + list(C.DRIVING_RESULTS),
      [2.6, 3.0, 1.0, 3.6, 1.5], size=11, row_h=0.34)
card(s, 0.6, 4.55, 6.0, 2.6, "Why the approach changed", [
    "Direct LLM control was too slow at about 2 s per decision, so the LLM moved to tactical planning.",
    "Direct RL control got stuck behind parked cars (29%), so we switched to a tactical action space.",
    "Research focus: a screen-grounded VLM agent, compared against the rule-based baseline.",
], size=12)
card(s, 6.75, 4.55, 6.0, 2.6, "New approach: benefits / drawbacks", [
    "**Benefit:** tolerates latency, explainable (reason field), reuses verified controllers",
    "**Drawback:** bounded by the autopilot's skills; full-route LLM runs still fail at times",
    "**Drawback:** relies on cloud LLMs and free-tier rate limits",
], size=12)

# 13. Design approach
s = content_slide(T_DAPPROACH, "Design Approach")
card(s, 0.6, 1.95, 6.0, 2.55, "Approach followed", [
    "Modular closed loop: Unity simulation, a local Python service (YOLO + LLM), and drivers swapped through DriveMode on one CarsController.",
    "One shared TrafficWorld registry for all road users, hazards and junctions; scenes generated from code.",
], size=14)
card(s, 6.75, 1.95, 6.0, 2.55, "Why", [
    "Drivers compared on identical, reproducible scenarios.",
    "Heavy ML stays on Python / GPU; LLM providers change without touching Unity.",
    "The simulator gives perception ground truth for free.",
], size=14)
card(s, 0.6, 4.65, 6.0, 2.5, "Drawbacks", [
    "HTTP round trips add latency to every decision.",
    "Traffic behaviours are not validated against real Indian traffic.",
    "Unity, YOLO and training share one laptop and a 6 GB GPU.",
], size=14)
card(s, 6.75, 4.65, 6.0, 2.5, "Alternatives considered", [
    "CARLA / AirSim: Unreal-based, heavy on a 6 GB GPU, Western road layouts.",
    "End-to-end learned driving: needs large driving datasets.",
    "mlagents-learn trainer: replaced by a custom PPO for BC warm start and tactical actions.",
], size=14)

# 14. Constraints, assumptions, dependencies
s = content_slide(T_CONSTR, "Design Constraints, Assumptions & Dependencies")
card(s, 0.6, 1.95, 3.95, 5.2, "Constraints", [
    "One laptop: i5-12450HX, 16 GB RAM, RTX 3050 6 GB",
    "Free-tier LLM APIs: rate limits, about 2 s latency",
    "Real-time physics; decisions must not block the frame",
    "Keyboard driver is Windows-only (Win32 SendInput)",
], size=14)
card(s, 4.7, 1.95, 3.95, 5.2, "Assumptions", [
    "Coded behaviours approximate Indian traffic well enough to stress drivers",
    "Simulator ground truth is exact",
    "Traffic keeps left",
    "COCO classes map onto Indian classes (e.g. autorickshaw matched as a vehicle)",
], size=14)
card(s, 8.8, 1.95, 3.95, 5.2, "Dependencies", [
    "Unity 6000.3.10f1, URP, MB Road System",
    "ML-Agents 4.0 + Inference Engine (ONNX)",
    "Ultralytics YOLO, PyTorch + CUDA, FastAPI / uvicorn",
    "Groq and Gemini APIs",
    "Sketchfab models (licences in CREDITS.md)",
], size=14)

# 15-18. Design description
for fig, title, cap in [
    ("class_diagram.png", "Design Description: Class Diagram", "Main Unity classes. CarsController hosts every driving mode; TrafficWorld is the shared registry."),
    ("use_case.png", "Design Description: Use Case Diagram", "Operator/presenter drives and demos; the researcher runs trials, scores runs and trains policies."),
    ("sequence.png", "Design Description: Sequence Diagram", "LLM planner loop (top) and perception loop (bottom), which run in parallel."),
    ("deployment.png", "Design Description: Packaging and Deployment", "Everything runs on one laptop; only LLM calls leave the machine (HTTPS)."),
]:
    s = content_slide(T_DDESC, title)
    picture(s, os.path.join(FIG, fig), 0.6, 1.9, 12.15, 4.9)
    caption(s, 0.6, 6.85, 12.15, cap)

# 19-21. Algorithms
s = content_slide(T_ALGO, "Algorithm & Pseudocode: LLM Tactical Planner")
code_box(s, 0.6, 1.95, 7.7, 5.2, C.PSEUDO_PLANNER, size=12.5)
card(s, 8.5, 1.95, 4.25, 5.2, "Key points", [
    "Asynchronous: the car keeps driving on the last decision while the LLM thinks.",
    "Validation rejects malformed or unsafe outputs.",
    "Provider fallback: Groq first, then Gemini.",
    "The safety shield (raycasts, corridor check, command age) acts after every decision.",
], size=14)

s = content_slide(T_ALGO, "Algorithm & Pseudocode: PPO with GAE")
code_box(s, 0.6, 1.95, 7.1, 4.0, C.PSEUDO_PPO, size=12)
table(s, 7.85, 1.95, 4.9, [("Hyperparameter", "Value")] + list(C.PPO_HPARAMS), [1.9, 2.3], size=10, row_h=0.42)

s = content_slide(T_ALGO, "Algorithm & Pseudocode: Autopilot (Pure Pursuit + IDM)")
code_box(s, 0.6, 1.95, 7.7, 3.0, C.PSEUDO_AUTOPILOT, size=13)
card(s, 8.5, 1.95, 4.25, 5.2, "Notes", [
    "Pure pursuit [20] steers toward a speed-dependent lookahead point on the planned route.",
    "IDM [19] keeps a safe gap to any registered actor in the corridor.",
    "Pass planner: TrafficWorld.CorridorClear checks the side lane before moving out.",
    "JunctionControl handles signals and informal priority.",
    "This autopilot is baseline E1 and the executor for the LLM and RL tactical commands.",
], size=14)
textbox(s, 0.6, 5.1, 7.7, 1.8, [
    dict(text="v: speed, v0: desired speed, s: gap, dv: closing speed, T: time headway, a / b: max acceleration / comfortable braking, L: wheelbase, Ld: lookahead distance.", bullet=None, size=11, color=GREY),
])

# 22. Progress
s = content_slide(T_PROGRESS, "Project Progress So Far")
table(s, 0.6, 1.95, 9.1, [("Module", "%", "Status")] + [(m, f"{p}%", st) for m, p, st in C.PROGRESS],
      [3.2, 0.6, 5.3], size=11, row_h=0.56, first_col_bold=True)
stat(s, 9.9, 2.3, 2.85, f"~{C.OVERALL}%", "overall completion (mean of modules, team estimate)")
card(s, 9.9, 3.9, 2.85, 3.1, "Next", [
    "Repeated trials (N >= 10)",
    "VLM agent trials E2/E3",
    "RL narrow-street curriculum",
    "Detector fine-tuning on IDD + sim frames",
    "Paper results sections",
], size=14)

# 23. Demo
s = content_slide(T_DEMO, "Project Demonstration")
textbox(s, 0.6, 1.95, 6.6, 5.2, [
    dict(text="**start_demo.bat** starts the detection + LLM server and checks GPU, /detect, /plan and the RL model", bullet="num"),
    dict(text="Open TestTown.unity and press Play; pick a mode on the on-screen panel (H toggles debug)", bullet="num"),
    dict(text="Manual drive (WASD) through the market road and narrow street", bullet="num"),
    dict(text="Rule-based autopilot: full route, signals, passing the broken-down car", bullet="num"),
    dict(text="LLM mode: planner decisions and reasons shown live", bullet="num"),
    dict(text="RL mode: tactical PPO policy passing parked cars", bullet="num"),
    dict(text="YOLO boxes on the detection camera", bullet="num"),
    dict(text="[To confirm: added since Review-1] Indian town dressing, LLM tactical planner, PPO tactical policy, detection ground-truth evaluation", bullet=None, size=12, space=12),
], size=14, space=7)
picture(s, os.path.join(FIG, "scene_signal.png"), 7.4, 1.95, 5.35, 3.2)
caption(s, 7.4, 5.2, 5.35, "Signalised junction in Test Town (debug overlays on)", size=11)

# 24. Timeline
s = content_slide(T_TIMELINE, "Timeline: Update on Pending Tasks")
picture(s, os.path.join(FIG, "timeline.png"), 0.6, 1.9, 12.15, 3.6)
textbox(s, 0.6, 5.65, 12.15, 1.5, [
    "Planned 5 Nov - 10 Dec 2026. Evaluation first (trials E1-E3), then analysis and the paper.",
    "[To fill: map each task to the milestones given in Review-1 of Phase 3]",
], size=13, space=6)

# 25. Conclusion
s = content_slide(T_CONCL, "Conclusion")
textbox(s, 0.6, 1.95, 12.15, 5.2, [
    "A reproducible Unity testbed now recreates Indian traffic: mixed vehicles, informal junctions, pedestrians, animals and hazards, with automatic ground truth.",
    "YOLOv8-L recognises vehicles well on simulated frames (car 91%, bus 100%) but misses distant and partly hidden pedestrians (41.7% recall).",
    "Splitting the work so the LLM plans and deterministic control executes made LLM driving workable: 4/4 single-road runs and 1/2 full-route runs without collisions.",
    "Tactical PPO beats direct-control RL at passing obstacles (60% vs 32%) and almost never gets stuck (1% vs 29%), but still hits road users in 19% of episodes.",
    "Next: repeated seeded trials for every driver, live trials of the screen-grounded VLM agent, and the paper.",
], size=16, space=12)
for i, (big, label) in enumerate([("56", "traffic agents in the town"), ("62.8%", "YOLO recall, simulated frames"),
                                  ("4 / 4", "LLM single-road runs, 0 collisions"), ("1%", "tactical RL stuck rate (vs 29%)")]):
    stat(s, 0.8 + i * 3.05, 5.75, 2.8, big, label)

# 26-27. References
refs = [f"[{i}] {r}" for i, r in enumerate(C.REFERENCES, 1)]
for part, chunk in ((1, refs[:12]), (2, refs[12:])):
    s = content_slide(T_REFS, f"References ({part}/2)")
    textbox(s, 0.6, 1.9, 12.15, 5.35, [dict(text=r, bullet=None, size=12.5, color=INK, space=7) for r in chunk])

# 28. Any other information
s = content_slide(T_OTHER, "Any Other Information")
card(s, 0.6, 1.95, 6.0, 2.65, "Repository layout", [
    "Assets/Scripts: driving, traffic, RL agent, clients",
    "Assets/Editor: town builder, drive checks, demo recorder",
    "DetectionServer: YOLO + LLM service, evaluation",
    "RL: PPO trainer, ONNX export;  paper: LaTeX draft",
], size=15)
card(s, 6.75, 1.95, 6.0, 2.65, "Reproducing results", [
    "Headless drive check: TestTownPlayCheck.RunFromCommandLine",
    "Detection: evaluate_detection.py --set <frames>",
    "Training: RL/ppo_train.py --num-envs 4",
], size=15)
card(s, 0.6, 4.75, 6.0, 2.4, "Team contribution", [
    "[To fill: member - modules owned]",
    "[To fill: member - modules owned]",
], size=15)
card(s, 6.75, 4.75, 6.0, 2.4, "Publication plan", [
    "Paper draft complete except results",
    "[To fill: target conference / journal]",
], size=15)

# 29. Thank you
clone(T_THANKS)

# ------------------------------------------------------------------ drop template originals
sld_ids = prs.slides._sldIdLst
for sld in list(sld_ids)[:17]:
    prs.part.drop_rel(sld.rId)
    sld_ids.remove(sld)

out = os.path.join(HERE, "Capstone_174_Review2.pptx")
prs.save(out)
print("saved", out, "slides:", len(prs.slides))
