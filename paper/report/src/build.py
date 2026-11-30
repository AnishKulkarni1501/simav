"""Builds the Capstone Phase-3 report (.docx) from the department template parts plus content.py.

Usage: python build.py <out.docx> [pages.json]
pages.json (optional) maps bookmark names to page numbers, produced by pages.py after a first build.
"""
import os, re, sys, json, shutil, zipfile, html
from PIL import Image

HERE = os.path.dirname(os.path.abspath(__file__))
RPT = os.path.dirname(HERE)
TPL = os.path.join(RPT, 'tpl')
sys.path.insert(0, HERE)
import content as C

OUT = sys.argv[1]
PAGES = json.load(open(sys.argv[2])) if len(sys.argv) > 2 and os.path.exists(sys.argv[2]) else {}

# ---------------------------------------------------------------- page geometry (A4, 2 cm margins)
PG_W, PG_H, MAR = 11906, 16838, 1134
TEXT_W = PG_W - 2 * MAR              # twips
TEXT_W_IN = TEXT_W / 1440.0
EMU = 914400

def esc(s):
    return html.escape(s, quote=False)

# ---------------------------------------------------------------- numbering of figures, tables, equations, citations
labels, cites, cite_order = {}, {}, []
fig_list, tab_list = [], []

def prepass():
    ch, nf, nt, ne = 0, 0, 0, 0
    appendix = None
    for item in C.DOC:
        k = item[0]
        if k == 'chapter':
            ch, nf, nt, ne = item[1], 0, 0, 0
        elif k == 'unnumbered':
            ch, nf, nt, ne = item[2] if len(item) > 2 else 'A', 0, 0, 0
        elif k == 'fig':
            nf += 1
            num = '%s.%d' % (ch, nf)
            if item[4]:
                labels[item[4]] = 'Figure ' + num
            fig_list.append((num, item[3], 'fig_%s' % num.replace('.', '_')))
        elif k == 'table':
            nt += 1
            num = '%s.%d' % (ch, nt)
            if len(item) > 6 and item[6]:
                labels[item[6]] = 'Table ' + num
            tab_list.append((num, item[1], 'tab_%s' % num.replace('.', '_')))
        elif k == 'eq':
            ne += 1
            num = '%s.%d' % (ch, ne)
            if item[2]:
                labels[item[2]] = '(%s)' % num
    # citation order: first appearance in text
    for item in C.DOC:
        for s in strings_of(item):
            for key in re.findall(r'\[@([\w,\s@-]+)\]', s):
                for k in [x.strip().lstrip('@') for x in key.split(',')]:
                    if k not in cites:
                        if k not in C.REFS:
                            raise SystemExit('unknown reference ' + k)
                        cites[k] = len(cites) + 1
                        cite_order.append(k)

def strings_of(item):
    out = []
    for x in item[1:]:
        if isinstance(x, str):
            out.append(x)
        elif isinstance(x, (list, tuple)):
            for y in x:
                if isinstance(y, str):
                    out.append(y)
                elif isinstance(y, (list, tuple)):
                    out += [z for z in y if isinstance(z, str)]
    return out

def resolve(s):
    def cite(m):
        ks = [x.strip().lstrip('@') for x in m.group(1).split(',')]
        return '[' + ', '.join(str(cites[k]) for k in ks) + ']'
    s = re.sub(r'\[@([\w,\s@-]+)\]', cite, s)
    def lab(m):
        if m.group(1) not in labels:
            raise SystemExit('unknown label ' + m.group(1))
        return labels[m.group(1)]
    return re.sub(r'\{(\w+:[\w-]+)\}', lab, s)

# ---------------------------------------------------------------- run / paragraph helpers
def rpr(size=24, bold=False, italic=False, font='Times New Roman', color=None):
    s = '<w:rPr><w:rFonts w:ascii="%s" w:hAnsi="%s" w:cs="%s" w:eastAsia="%s"/>' % (font, font, font, font)
    if bold: s += '<w:b/><w:bCs/>'
    if italic: s += '<w:i/><w:iCs/>'
    if color: s += '<w:color w:val="%s"/>' % color
    s += '<w:sz w:val="%d"/><w:szCs w:val="%d"/></w:rPr>' % (size, size)
    return s

def runs(text, size=24, bold=False, italic=False, font='Times New Roman'):
    """Inline markup: **bold**, *italic*, `mono`, ^{sup}, _{sub}."""
    text = resolve(text)
    # Keep a number with its unit on one line ("3.5 m", "170 ms", "40 km/h").
    text = re.sub(r'(?<=\d) (?=(?:m|km|s|ms|mm|cm|px|GB|MB|km/h|m/s|pt)(?![\w/]))', ' ', text)
    out = []
    for tok in re.split(r'(\*\*.+?\*\*|\*[^*\s][^*]*?\*|`[^`]+`|\^\{[^}]+\}|_\{[^}]+\})', text):
        if not tok:
            continue
        b, i, f, va = bold, italic, font, None
        if tok.startswith('**'):
            tok, b = tok[2:-2], True
        elif tok.startswith('*') and len(tok) > 1:
            tok, i = tok[1:-1], True
        elif tok.startswith('`'):
            tok, f = tok[1:-1], 'Courier New'
        elif tok.startswith('^{'):
            tok, va = tok[2:-1], 'superscript'
        elif tok.startswith('_{'):
            tok, va = tok[2:-1], 'subscript'
        sz = size - 2 if f == 'Courier New' else size
        r = rpr(sz, b, i, f)
        if va:
            r = r.replace('</w:rPr>', '<w:vertAlign w:val="%s"/></w:rPr>' % va)
        out.append('<w:r>%s<w:t xml:space="preserve">%s</w:t></w:r>' % (r, esc(tok)))
    return ''.join(out)

bm_id = [100]
def bookmark(name, inner):
    bm_id[0] += 1
    return '<w:bookmarkStart w:id="%d" w:name="%s"/>%s<w:bookmarkEnd w:id="%d"/>' % (bm_id[0], name, inner, bm_id[0])

def para(content, jc='both', line=360, before=0, after=120, ind=None, keep=False, outline=None, extra=''):
    p = '<w:pPr>'
    if keep: p += '<w:keepNext/>'
    p += '<w:spacing w:before="%d" w:after="%d" w:line="%d" w:lineRule="auto"/>' % (before, after, line)
    if ind: p += ind
    p += '<w:jc w:val="%s"/>' % jc
    if outline is not None: p += '<w:outlineLvl w:val="%d"/>' % outline
    p += extra + '</w:pPr>'
    return '<w:p>%s%s</w:p>' % (p, content)

def pagebreak():
    return '<w:p><w:r><w:br w:type="page"/></w:r></w:p>'

# ---------------------------------------------------------------- images
media = []   # (rid, src, name)
def image_run(path, width_in, max_h_in=8.3):
    path = os.path.expandvars(path)
    w, h = Image.open(path).size
    width_in = min(width_in, TEXT_W_IN)
    height_in = width_in * h / w
    if height_in > max_h_in:
        height_in = max_h_in
        width_in = height_in * w / h
    idx = len(media) + 1
    rid = 'rIdImg%d' % idx
    ext = os.path.splitext(path)[1].lower().replace('.jpeg', '.jpg')
    name = 'fig%d%s' % (idx, ext)
    media.append((rid, path, name))
    cx, cy = int(width_in * EMU), int(height_in * EMU)
    return ('<w:r><w:drawing><wp:inline distT="0" distB="0" distL="0" distR="0"><wp:extent cx="%d" cy="%d"/>'
            '<wp:docPr id="%d" name="Figure %d"/><wp:cNvGraphicFramePr><a:graphicFrameLocks xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main" noChangeAspect="1"/></wp:cNvGraphicFramePr>'
            '<a:graphic xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main"><a:graphicData uri="http://schemas.openxmlformats.org/drawingml/2006/picture">'
            '<pic:pic xmlns:pic="http://schemas.openxmlformats.org/drawingml/2006/picture"><pic:nvPicPr><pic:cNvPr id="%d" name="%s"/><pic:cNvPicPr/></pic:nvPicPr>'
            '<pic:blipFill><a:blip r:embed="%s"/><a:stretch><a:fillRect/></a:stretch></pic:blipFill>'
            '<pic:spPr><a:xfrm><a:off x="0" y="0"/><a:ext cx="%d" cy="%d"/></a:xfrm><a:prstGeom prst="rect"><a:avLst/></a:prstGeom></pic:spPr></pic:pic>'
            '</a:graphicData></a:graphic></wp:inline></w:drawing></w:r>') % (cx, cy, 1000 + idx, idx, 1000 + idx, name, rid, cx, cy)

# ---------------------------------------------------------------- tables
def cell(text, w, header=False, size=20, jc='left', fill=None, keep=False):
    shade = '<w:shd w:val="clear" w:color="auto" w:fill="%s"/>' % (fill or ('D9E2F3' if header else 'FFFFFF'))
    paras = ''.join(para(runs(t, size, bold=header), jc=jc, line=240, after=0, keep=keep) for t in text.split('\n'))
    return '<w:tc><w:tcPr><w:tcW w:w="%d" w:type="dxa"/>%s<w:tcMar><w:top w:w="40" w:type="dxa"/><w:bottom w:w="40" w:type="dxa"/></w:tcMar></w:tcPr>%s</w:tc>' % (w, shade, paras)

def table_xml(header, rows, widths, size=20, borders=True, header_row=True):
    total = sum(widths)
    widths = [int(w * TEXT_W / total) for w in widths] if total > TEXT_W or total < TEXT_W * 0.5 else widths
    b = 'single' if borders else 'nil'
    x = ('<w:tbl><w:tblPr><w:tblW w:w="%d" w:type="dxa"/><w:jc w:val="center"/><w:tblBorders>' % sum(widths) +
         ''.join('<w:%s w:val="%s" w:sz="4" w:space="0" w:color="808080"/>' % (s, b) for s in ('top', 'left', 'bottom', 'right', 'insideH', 'insideV')) +
         '</w:tblBorders><w:tblLayout w:type="fixed"/><w:tblCellMar><w:left w:w="80" w:type="dxa"/><w:right w:w="80" w:type="dxa"/></w:tblCellMar></w:tblPr><w:tblGrid>' +
         ''.join('<w:gridCol w:w="%d"/>' % w for w in widths) + '</w:tblGrid>')
    # Short tables stay on one page: every row but the last is kept with the next.
    short = len(rows) <= 8
    if header_row and header:
        x += '<w:tr><w:trPr><w:tblHeader/><w:cantSplit/></w:trPr>' + ''.join(cell(h, w, True, size, keep=short) for h, w in zip(header, widths)) + '</w:tr>'
    for i, r in enumerate(rows):
        keep = short and i < len(rows) - 1
        x += '<w:tr><w:trPr><w:cantSplit/></w:trPr>' + ''.join(cell(str(c), w, False, size, keep=keep) for c, w in zip(r, widths)) + '</w:tr>'
    return x + '</w:tbl>'

# ---------------------------------------------------------------- sections
HDR = '<w:headerReference w:type="default" r:id="rId7"/><w:headerReference w:type="first" r:id="rId6"/><w:footerReference w:type="default" r:id="rId9"/><w:footerReference w:type="first" r:id="rId11"/>'
def sect(start=None, chapter=True, extra_top=MAR):
    s = '<w:sectPr>' + (HDR if chapter else '') + '<w:type w:val="nextPage"/><w:pgSz w:w="%d" w:h="%d"/>' % (PG_W, PG_H)
    s += '<w:pgMar w:top="%d" w:right="%d" w:bottom="%d" w:left="%d" w:header="567" w:footer="567" w:gutter="0"/>' % (extra_top, MAR, MAR, MAR)
    if start: s += '<w:pgNumType w:start="%d"/>' % start
    if chapter: s += '<w:titlePg/>'
    return s + '</w:sectPr>'

def end_section(sectpr):
    return '<w:p><w:pPr>%s</w:pPr></w:p>' % sectpr

# ---------------------------------------------------------------- body rendering
toc = []   # (level, number, title, bookmark)
def render_body():
    out = []
    ch = None
    first = True
    heading_n = [0]
    def bm(prefix):
        heading_n[0] += 1
        return '%s_%d' % (prefix, heading_n[0])
    fig_i = tab_i = eq_i = 0
    chap_key = None
    for item in C.DOC:
        k = item[0]
        if k in ('chapter', 'unnumbered'):
            if ch is not None:
                out.append(end_section(sect(start=1 if first else None)))
                first = False
            ch = item
            if k == 'chapter':
                chap_key, fig_i, tab_i, eq_i = item[1], 0, 0, 0
                name = bm('ch')
                toc.append((1, str(item[1]), item[2], name))
                out.append(para(bookmark(name, runs('CHAPTER %d' % item[1], 36, bold=True)), jc='left', after=240, outline=0))
                out.append(para(runs(item[2].upper(), 36, bold=True), jc='center', after=360))
            else:
                chap_key, fig_i, tab_i, eq_i = (item[2] if len(item) > 2 else 'A'), 0, 0, 0
                name = bm('un')
                toc.append((1, '', item[1], name))
                out.append(para(bookmark(name, runs(item[1].upper(), 36, bold=True)), jc='center', after=360, outline=0))
        elif k == 'h2':
            name = bm('h2')
            num, _, title = item[1].partition(' ')
            toc.append((2, num, title, name))
            out.append(para(bookmark(name, runs(item[1], 32, bold=True)), jc='left', before=240, after=120, keep=True, outline=1))
        elif k == 'h3':
            name = bm('h3')
            num, _, title = item[1].partition(' ')
            toc.append((3, num, title, name))
            out.append(para(bookmark(name, runs(item[1], 28, bold=True)), jc='left', before=180, after=100, keep=True, outline=2))
        elif k == 'p':
            out.append(para(runs(item[1])))
        elif k == 'pl':   # left-aligned paragraph (no justification), e.g. lead-in lines
            out.append(para(runs(item[1]), jc='left'))
        elif k == 'bullets':
            for b in item[1]:
                out.append(para(runs(b), after=60, extra='<w:numPr><w:ilvl w:val="0"/><w:numId w:val="1"/></w:numPr>',
                                ind='<w:ind w:left="720" w:hanging="360"/>'))
        elif k == 'numbered':
            numid = item[2] if len(item) > 2 else 2
            for b in item[1]:
                out.append(para(runs(b), after=60, extra='<w:numPr><w:ilvl w:val="0"/><w:numId w:val="%d"/></w:numPr>' % numid,
                                ind='<w:ind w:left="720" w:hanging="360"/>'))
        elif k == 'fig':
            fig_i += 1
            num = '%s.%d' % (chap_key, fig_i)
            out.append(para(image_run(item[1], item[2]), jc='center', line=240, before=120, after=60, keep=True))
            out.append(para(bookmark('fig_%s' % num.replace('.', '_'), runs('Figure %s: ' % num, 22, bold=True) + runs(item[3], 22)),
                            jc='center', line=240, after=200))
        elif k == 'table':
            tab_i += 1
            num = '%s.%d' % (chap_key, tab_i)
            _, cap, header, rows, widths = item[:5]
            size = item[5] if len(item) > 5 and item[5] else 20
            out.append(para(bookmark('tab_%s' % num.replace('.', '_'), runs('Table %s: ' % num, 22, bold=True) + runs(cap, 22)),
                            jc='center', line=240, before=120, after=80, keep=True))
            out.append(table_xml(header, rows, widths, size))
            out.append(para('', line=240, after=120))
        elif k == 'eq':
            eq_i += 1
            num = '%s.%d' % (chap_key, eq_i)
            tabs = '<w:tabs><w:tab w:val="center" w:pos="%d"/><w:tab w:val="right" w:pos="%d"/></w:tabs>' % (TEXT_W // 2, TEXT_W)
            out.append(para('<w:r><w:tab/></w:r>' + runs(item[1], 24, italic=False, font='Cambria Math') + '<w:r><w:tab/></w:r>' + runs('(%s)' % num),
                            jc='left', before=60, after=120, extra=tabs))
        elif k == 'code':
            shade = '<w:shd w:val="clear" w:color="auto" w:fill="F2F2F2"/><w:pBdr><w:left w:val="single" w:sz="12" w:space="6" w:color="7F7F7F"/></w:pBdr>'
            lines = item[1].strip('\n').split('\n')
            for j, ln in enumerate(lines):
                out.append(para('<w:r>%s<w:t xml:space="preserve">%s</w:t></w:r>' % (rpr(17, font='Courier New'), esc(ln)), jc='left', line=240,
                                before=60 if j == 0 else 0, after=60 if j == len(lines) - 1 else 0, ind='<w:ind w:left="284"/>', extra=shade, keep=j < len(lines) - 1))
            out.append(para('', line=240, after=60))
        elif k == 'refs':
            for i, key in enumerate(cite_order, 1):
                out.append(para(runs('[%d]  ' % i) + runs(C.REFS[key]), jc='left', line=300, after=100,
                                ind='<w:ind w:left="567" w:hanging="567"/>'))
        elif k == 'pagebreak':
            out.append(pagebreak())
        else:
            raise SystemExit('unknown item ' + k)
    out.append('__FINAL_SECT__')
    return out

# ---------------------------------------------------------------- front matter from the template
def body_parts(d):
    x = open(os.path.join(TPL, d, 'word', 'document.xml'), encoding='utf8').read()
    b = x[x.find('<w:body>') + 8: x.rfind('</w:body>')]
    sp = b.rfind('<w:sectPr')
    return b[:sp], b[sp:]

def fill(xml, pairs):
    for a, b in pairs:
        if a not in xml:
            raise SystemExit('template text not found: ' + a)
        xml = xml.replace(a, b)
    return xml

def merge_runs_text(xml):
    """Join adjacent runs inside each paragraph when they share formatting so placeholders become findable."""
    def fix(p):
        prev = None
        def repl(m):
            return m.group(0)
        # remove proofing marks and rsid attributes which split runs
        p = re.sub(r'<w:proofErr [^>]*/>', '', p)
        p = re.sub(r' w:rsid\w*="[^"]*"', '', p)
        # merge <w:r><rPr X/><w:t>a</w:t></w:r><w:r><rPr X/><w:t>b</w:t></w:r>
        pat = re.compile(r'<w:r>(<w:rPr>(?:(?!</w:rPr>).)*</w:rPr>)?<w:t(?: xml:space="preserve")?>([^<]*)</w:t></w:r><w:r>(<w:rPr>(?:(?!</w:rPr>).)*</w:rPr>)?<w:t(?: xml:space="preserve")?>([^<]*)</w:t></w:r>', re.S)
        while True:
            m = None
            for m in pat.finditer(p):
                if (m.group(1) or '') == (m.group(3) or ''):
                    break
            else:
                m = None
            if not m:
                break
            p = p[:m.start()] + '<w:r>%s<w:t xml:space="preserve">%s%s</w:t></w:r>' % (m.group(1) or '', m.group(2), m.group(4)) + p[m.end():]
        return p
    return re.sub(r'<w:p[ >].*?</w:p>', lambda m: fix(m.group(0)), xml, flags=re.S)

def front_matter():
    T = C.META
    cover, cover_sect = body_parts('Page_1-2')
    cover = merge_runs_text(cover)
    names = T['names']; srns = T['srns']
    # Cover and certificate
    cover = cover.replace('rId6', 'rIdLogo')
    cover = cover.replace('“Title of the project”', '“%s”' % T['title']).replace('‘Title of the project’', '‘%s’' % T['title'])
    cover = cover.replace('“Title of the project”', '“%s”' % T['title'])
    cover = cover.replace('Title of the project', esc(T['title']))
    # Certificate title: break after "Vehicles" as on the cover, so it stays inside the border.
    n_br = cover.count('Autonomous Vehicles Environment for India’')
    cover = cover.replace('Autonomous Vehicles Environment for India’',
                          'Autonomous Vehicles</w:t><w:br/><w:t xml:space="preserve">Environment for India’')
    if n_br != 1:
        print('WARNING: certificate title line break applied %d times' % n_br)
    # The team spans two programmes (PES2UG23AM062 is CSE with AI & ML).
    for a, b in ((T['degree_cover_from'], T['degree_cover_to']), (T['degree_cert_from'], T['degree_cert_to'])):
        if cover.count(a) != 1:
            print('WARNING: degree text %r found %d times' % (a, cover.count(a)))
        cover = cover.replace(a, b)
    cover = re.sub(r'(<w:t(?: xml:space="preserve")?>)\s+(Submitted in partial)', lambda m: m.group(1) + m.group(2), cover)
    for i in range(4):
        cover = cover.replace('>SRN%d<' % (i + 1), '>%s<' % srns[i], 1)
    for n in names:
        cover = re.sub(r'(<w:t(?: xml:space="preserve")?>)Name ?(</w:t>)', lambda m: m.group(1) + esc(n) + m.group(2), cover, count=1)
    for n in names:
        cover = re.sub(r'(<w:t(?: xml:space="preserve")?>)Name ?(</w:t>)', lambda m: m.group(1) + esc(n) + m.group(2), cover, count=1)
    for s in srns:
        cover = re.sub(r'&lt;SRN ?&gt;', esc(s), cover, count=1)
    cover = cover.replace('Prof. Guide Name', esc(T['guide'])).replace('&lt;Name of the Guide&gt;', esc(T['guide']))
    cover = re.sub(r'(<w:t(?: xml:space="preserve")?>)Designation(</w:t>)', lambda m: m.group(1) + esc(T['designation']) + m.group(2), cover)
    left = re.findall(r'Title of the project|>Name ?<|SRN\d|&lt;SRN|Guide Name|>Designation<', cover)
    if left:
        print('WARNING: unreplaced cover placeholders', left)
    # A4 is taller than the template's Letter page: force the certificate (second logo) onto its own page
    ps_c = list(re.finditer(r'<w:p[ >](?:(?!</w:p>).)*?<w:drawing>.*?</w:p>', cover, re.S))
    ps_c = [m for m in re.finditer(r'<w:p[ >](?:(?!</w:p>).)*?</w:p>', cover, re.S) if 'w:drawing' in m.group(0) and 'lastRenderedPageBreak' in m.group(0)]
    if len(ps_c) >= 1:
        p2 = ps_c[0]
        seg = p2.group(0)
        if '<w:pPr>' in seg:
            seg2 = seg.replace('<w:pPr>', '<w:pPr><w:pageBreakBefore/>', 1)
        else:
            k = seg.find('>') + 1
            seg2 = seg[:k] + '<w:pPr><w:pageBreakBefore/></w:pPr>' + seg[k:]
        cover = cover[:p2.start()] + seg2 + cover[p2.end():]
    else:
        print('WARNING: second cover logo not found')
    cover_sect = re.sub(r'<w:pgSz [^>]*/>', '<w:pgSz w:w="%d" w:h="%d"/>' % (PG_W, PG_H), cover_sect)

    decl, decl_sect = body_parts('Page_3-8')
    decl = merge_runs_text(decl)
    ps = re.findall(r'<w:p[ >].*?</w:p>|<w:tbl>.*?</w:tbl>', decl, re.S)
    def idx(t):
        for i, p in enumerate(ps):
            if t in ''.join(re.findall(r'<w:t[^>]*>([^<]*)</w:t>', p)):
                return i
        raise SystemExit('missing ' + t)
    i_ack, i_abs, i_toc, i_lof, i_lot = idx('ACKNOWLEDGEMENT'), idx('ABSTRACT'), idx('TABLE OF CONTENTS'), idx('LIST OF FIGURES'), idx('LIST OF TABLES')
    declaration = ''.join(ps[:i_ack])
    declaration = declaration.replace('“Title of the project”', '“%s”' % T['title']).replace('“Title of the project”', '“%s”' % T['title'])
    declaration = declaration.replace('Title of the project', esc(T['title']))
    declaration = declaration.replace('&lt;Prof. Guide Name, Designation&gt;', esc('%s, %s' % (T['guide'], T['designation'])))
    for s in srns:
        declaration = re.sub(r'&lt;SRN ?&gt;', esc(s), declaration, count=1)
    for n in names:
        declaration = re.sub(r'&lt;Name ?&gt;', esc(n), declaration, count=1)
    # SRN | Name | Signature, as in the template, with a line to sign on.
    declaration = declaration.replace('&lt;Signature&gt;', '________________')
    # Widths: SRNs and the longest name fit on one line at 14 pt bold, plus room to sign. The template
    # table is 7288 wide and indented 2403, which would squeeze the columns, so widen and centre it.
    if declaration.count('<w:tblW w:w="7288" w:type="dxa"/><w:tblInd w:w="2403" w:type="dxa"/>') != 1:
        print('WARNING: declaration table width not found')
    declaration = declaration.replace('<w:tblW w:w="7288" w:type="dxa"/><w:tblInd w:w="2403" w:type="dxa"/>',
                                      '<w:tblW w:w="9100" w:type="dxa"/><w:tblInd w:w="270" w:type="dxa"/>')
    declaration = declaration.replace('<w:gridCol w:w="2611"/><w:gridCol w:w="2470"/><w:gridCol w:w="2207"/>', '<w:gridCol w:w="2500"/><w:gridCol w:w="4200"/><w:gridCol w:w="2400"/>')
    declaration = declaration.replace('<w:tcW w:w="2611" w:type="dxa"/>', '<w:tcW w:w="2500" w:type="dxa"/>').replace('<w:tcW w:w="2470" w:type="dxa"/>', '<w:tcW w:w="4200" w:type="dxa"/>').replace('<w:tcW w:w="2207" w:type="dxa"/>', '<w:tcW w:w="2400" w:type="dxa"/>')
    if declaration.count(T['degree_decl_from']) != 1:
        print('WARNING: declaration degree text found %d times' % declaration.count(T['degree_decl_from']))
    declaration = declaration.replace(T['degree_decl_from'], T['degree_decl_to'])
    if re.search(r'Title of the project|&lt;SRN|&lt;Name|Guide Name', declaration):
        print('WARNING: unreplaced declaration placeholders')
    def heading(i):
        # The template heading, starting a new page itself (a separate page-break paragraph could land
        # alone on a page after a full table), followed by about 15 pt of space as on the Declaration page.
        p = ps[i]
        if '<w:pPr>' not in p:
            raise SystemExit('front-matter heading without pPr')
        p = p.replace('<w:pPr>', '<w:pPr><w:pageBreakBefore/>', 1)
        return p + '<w:p><w:pPr><w:spacing w:before="0" w:after="0" w:line="300" w:lineRule="exact"/></w:pPr></w:p>'
    fm = [cover, '<w:p><w:pPr>%s</w:pPr></w:p>' % cover_sect, declaration, heading(i_ack)]
    for t in C.ACK:
        fm.append(para(runs(t, 28), line=360, after=200))
    fm += [heading(i_abs)]
    for t in C.ABSTRACT:
        fm.append(para(runs(t, 28), line=360, after=200))
    # Table of contents
    fm += [heading(i_toc)]
    rows = []
    for lvl, num, title, name in toc:
        if lvl > 2:
            continue
        pg = PAGES.get(name, '')
        rows.append((lvl, num, title, '%02d' % pg if isinstance(pg, int) else ''))
    fm.append(toc_table(rows))
    fm += [heading(i_lof), list_table('Figure No.', fig_list)]
    fm += [heading(i_lot), list_table('Table No.', tab_list)]
    decl_sect = re.sub(r'<w:pgSz [^>]*/>', '<w:pgSz w:w="%d" w:h="%d"/>' % (PG_W, PG_H), decl_sect)
    decl_sect = re.sub(r'<w:pgMar [^>]*/>', '<w:pgMar w:top="%d" w:right="%d" w:bottom="%d" w:left="%d" w:header="0" w:footer="0" w:gutter="0"/>' % (MAR, MAR, MAR, MAR), decl_sect)
    fm.append('<w:p><w:pPr>%s</w:pPr></w:p>' % decl_sect.replace('<w:sectPr', '<w:sectPr', 1))
    return ''.join(fm)

def toc_table(rows):
    widths = [1300, TEXT_W - 1300 - 1100, 1100]
    x = ('<w:tbl><w:tblPr><w:tblW w:w="%d" w:type="dxa"/><w:tblBorders>' % TEXT_W +
         ''.join('<w:%s w:val="nil"/>' % s for s in ('top', 'left', 'bottom', 'right', 'insideH', 'insideV')) +
         '</w:tblBorders><w:tblLayout w:type="fixed"/></w:tblPr><w:tblGrid>' + ''.join('<w:gridCol w:w="%d"/>' % w for w in widths) + '</w:tblGrid>')
    def c(t, w, bold, jc='left', ind=0, size=24):
        return '<w:tc><w:tcPr><w:tcW w:w="%d" w:type="dxa"/></w:tcPr>%s</w:tc>' % (
            w, para(runs(t, size, bold=bold), jc=jc, line=240, before=12, after=12, ind='<w:ind w:left="%d"/>' % ind if ind else None))
    x += '<w:tr>' + c('Chapter No.', widths[0], True, size=28) + c('Title', widths[1], True, 'center', size=28) + c('Page No.', widths[2], True, 'right', size=28) + '</w:tr>'
    for lvl, num, title, pg in rows:
        if lvl == 1:
            x += '<w:tr>' + c(num + '.' if num else '', widths[0], True, 'center') + c(title.upper(), widths[1], True) + c(pg, widths[2], True, 'right') + '</w:tr>'
        else:
            x += '<w:tr>' + c('', widths[0], False) + c('%s %s' % (num, title), widths[1], False, ind=400) + c(pg, widths[2], False, 'right') + '</w:tr>'
    return x + '</w:tbl>'

def list_table(first, items):
    widths = [1500, TEXT_W - 1500 - 1100, 1100]
    x = ('<w:tbl><w:tblPr><w:tblW w:w="%d" w:type="dxa"/><w:tblBorders>' % TEXT_W +
         ''.join('<w:%s w:val="nil"/>' % s for s in ('top', 'left', 'bottom', 'right', 'insideH', 'insideV')) +
         '</w:tblBorders><w:tblLayout w:type="fixed"/></w:tblPr><w:tblGrid>' + ''.join('<w:gridCol w:w="%d"/>' % w for w in widths) + '</w:tblGrid>')
    def c(t, w, bold, jc='left', size=24):
        return '<w:tc><w:tcPr><w:tcW w:w="%d" w:type="dxa"/></w:tcPr>%s</w:tc>' % (w, para(runs(t, size, bold=bold), jc=jc, line=240, before=40, after=40))
    x += '<w:tr><w:trPr><w:tblHeader/></w:trPr>' + c(first, widths[0], True, size=28) + c('Title', widths[1], True, 'center', size=28) + c('Page No.', widths[2], True, 'right', size=28) + '</w:tr>'
    for num, title, name in items:
        pg = PAGES.get(name, '')
        x += '<w:tr>' + c(num, widths[0], False) + c(resolve(title), widths[1], False) + c('%02d' % pg if isinstance(pg, int) else '', widths[2], False, 'right') + '</w:tr>'
    return x + '</w:tbl>'

# ---------------------------------------------------------------- package assembly
NUMBERING = ('<?xml version="1.0" encoding="UTF-8" standalone="yes"?><w:numbering xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main">'
             '<w:abstractNum w:abstractNumId="0"><w:multiLevelType w:val="singleLevel"/><w:lvl w:ilvl="0"><w:start w:val="1"/><w:numFmt w:val="bullet"/><w:lvlText w:val="•"/><w:lvlJc w:val="left"/><w:pPr><w:ind w:left="720" w:hanging="360"/></w:pPr><w:rPr><w:rFonts w:ascii="Times New Roman" w:hAnsi="Times New Roman"/></w:rPr></w:lvl></w:abstractNum>'
             '<w:abstractNum w:abstractNumId="1"><w:multiLevelType w:val="singleLevel"/><w:lvl w:ilvl="0"><w:start w:val="1"/><w:numFmt w:val="decimal"/><w:lvlText w:val="%1."/><w:lvlJc w:val="left"/><w:pPr><w:ind w:left="720" w:hanging="360"/></w:pPr><w:rPr><w:rFonts w:ascii="Times New Roman" w:hAnsi="Times New Roman"/></w:rPr></w:lvl></w:abstractNum>'
             '<w:num w:numId="1"><w:abstractNumId w:val="0"/></w:num>' +
             ''.join('<w:num w:numId="%d"><w:abstractNumId w:val="1"/><w:lvlOverride w:ilvl="0"><w:startOverride w:val="1"/></w:lvlOverride></w:num>' % n for n in range(2, 40)) +
             '</w:numbering>')

def build():
    prepass()
    body = render_body()
    fm = front_matter()
    final = sect(start=None)
    xml_body = fm + ''.join(body).replace('__FINAL_SECT__', '') + final
    base = os.path.join(TPL, 'Page_10_onwards')
    work = os.path.join(RPT, 'work')
    shutil.rmtree(work, ignore_errors=True)
    shutil.copytree(base, work)
    W = lambda *p: os.path.join(work, 'word', *p)
    doc = open(W('document.xml'), encoding='utf8').read()
    head = doc[:doc.find('<w:body>') + 8]
    if 'xmlns:wp=' not in head:
        raise SystemExit('namespace wp missing')
    open(W('document.xml'), 'w', encoding='utf8').write(head + xml_body + '</w:body></w:document>')
    # header: project title; trim underline to the A4 text width
    h = open(W('header2.xml'), encoding='utf8').read()
    h = h.replace('&lt;Project Title&gt;', esc(C.META['short_title']))
    # The logo sat 0.27 cm from the paper edge: move only the logo 0.25 cm down (header distance unchanged).
    if h.count('<wp:posOffset>-262645</wp:posOffset>') != 1:
        raise SystemExit('header logo offset not found')
    h = h.replace('<wp:posOffset>-262645</wp:posOffset>', '<wp:posOffset>-172645</wp:posOffset>')
    h = re.sub(r'<w:p ((?:(?!<w:p ).)*?)<w:t>_{20,}</w:t></w:r></w:p>',
               lambda m: '<w:p><w:pPr><w:pBdr><w:bottom w:val="single" w:sz="6" w:space="1" w:color="000000"/></w:pBdr><w:spacing w:after="0"/></w:pPr></w:p>', h, flags=re.S)
    open(W('header2.xml'), 'w', encoding='utf8').write(h)
    # footer: PAGE field, table to text width; first-page footer = same footer
    f = open(W('footer2.xml'), encoding='utf8').read()
    f = re.sub(r'<w:t>Page</w:t></w:r><w:r[^>]*>(<w:rPr>.*?</w:rPr>)<w:t xml:space="preserve"> No.</w:t></w:r><w:r>(<w:rPr>.*?</w:rPr>)<w:t xml:space="preserve">  </w:t></w:r>',
               lambda m: '<w:t xml:space="preserve"> </w:t></w:r><w:r>%s<w:fldChar w:fldCharType="begin"/></w:r><w:r>%s<w:instrText xml:space="preserve"> PAGE </w:instrText></w:r><w:r>%s<w:fldChar w:fldCharType="separate"/></w:r><w:r>%s<w:t>1</w:t></w:r><w:r>%s<w:fldChar w:fldCharType="end"/></w:r>' % ((m.group(1),) * 5), f, flags=re.S)
    if 'PAGE' not in f:
        raise SystemExit('footer page field not inserted')
    grid = re.findall(r'<w:gridCol w:w="(\d+)"/>', f)
    tot = sum(int(g) for g in grid)
    for g in grid:
        f = f.replace('<w:gridCol w:w="%s"/>' % g, '<w:gridCol w:w="%d"/>' % (int(g) * TEXT_W // tot), 1)
        f = f.replace('<w:tcW w:w="%s" w:type="dxa"/>' % g, '<w:tcW w:w="%d" w:type="dxa"/>' % (int(g) * TEXT_W // tot), 1)
    f = re.sub(r'<w:t>_{20,}</w:t>', '<w:t></w:t>', f)
    f = f.replace('<w:tbl>', '<w:p><w:pPr><w:pBdr><w:top w:val="single" w:sz="6" w:space="1" w:color="000000"/></w:pBdr><w:spacing w:after="0"/></w:pPr></w:p><w:tbl>', 1)
    open(W('footer2.xml'), 'w', encoding='utf8').write(f)
    shutil.copy(W('footer2.xml'), W('footer3.xml'))
    # media + relationships
    rels = open(W('_rels', 'document.xml.rels'), encoding='utf8').read()
    add = '<Relationship Id="rIdLogo" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/image" Target="media/image1.jpg"/>'
    add += '<Relationship Id="rIdNum" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/numbering" Target="numbering.xml"/>'
    for rid, src, name in media:
        shutil.copy(src, W('media', name))
        add += '<Relationship Id="%s" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/image" Target="media/%s"/>' % (rid, name)
    open(W('_rels', 'document.xml.rels'), 'w', encoding='utf8').write(rels.replace('</Relationships>', add + '</Relationships>'))
    open(W('numbering.xml'), 'w', encoding='utf8').write(NUMBERING)
    ct = open(os.path.join(work, '[Content_Types].xml'), encoding='utf8').read()
    if 'Extension="png"' not in ct:
        ct = ct.replace('<Default Extension="xml"', '<Default Extension="png" ContentType="image/png"/><Default Extension="xml"')
    if 'Extension="jpg"' not in ct and 'Extension="jpeg"' not in ct:
        ct = ct.replace('<Default Extension="xml"', '<Default Extension="jpg" ContentType="image/jpeg"/><Default Extension="xml"')
    elif 'Extension="jpg"' not in ct:
        ct = ct.replace('<Default Extension="xml"', '<Default Extension="jpg" ContentType="image/jpeg"/><Default Extension="xml"')
    ct = ct.replace('</Types>', '<Override PartName="/word/numbering.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.numbering+xml"/></Types>')
    open(os.path.join(work, '[Content_Types].xml'), 'w', encoding='utf8').write(ct)
    # zip (files only, no directory entries)
    if os.path.exists(OUT):
        os.remove(OUT)
    with zipfile.ZipFile(OUT, 'w', zipfile.ZIP_DEFLATED) as z:
        z.write(os.path.join(work, '[Content_Types].xml'), '[Content_Types].xml')
        for root, _, files in os.walk(work):
            for fn in files:
                full = os.path.join(root, fn)
                arc = os.path.relpath(full, work).replace(os.sep, '/')
                if arc != '[Content_Types].xml':
                    z.write(full, arc)
    words = sum(len(re.sub(r'[*`]', '', s).split()) for it in C.DOC for s in strings_of(it) if it[0] in ('p', 'pl', 'bullets', 'numbered'))
    print('built', OUT, '| figures', len(fig_list), '| tables', len(tab_list), '| refs', len(cite_order), '| body words ~', words)
    json.dump({'toc': [t[3] for t in toc], 'figs': [f[2] for f in fig_list], 'tabs': [t[2] for t in tab_list]}, open(os.path.join(RPT, 'bookmarks.json'), 'w'))

build()
