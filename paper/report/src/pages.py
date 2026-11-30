"""pages.py report.docx bookmarks.json pages.json [pdf] -> page number (as printed) of every bookmark; optional PDF export."""
import sys, os, json, win32com.client, pythoncom
src, bms, out = [os.path.abspath(a) for a in sys.argv[1:4]]
pdf = os.path.abspath(sys.argv[4]) if len(sys.argv) > 4 else None
names = json.load(open(bms))
names = names['toc'] + names['figs'] + names['tabs']
pythoncom.CoInitialize()
word = win32com.client.DispatchEx('Word.Application'); word.Visible = False; word.DisplayAlerts = 0
try:
    d = word.Documents.Open(src, ReadOnly=True, AddToRecentFiles=False)
    d.Repaginate()
    res, missing = {}, []
    for n in names:
        if d.Bookmarks.Exists(n):
            res[n] = int(d.Bookmarks(n).Range.Information(1))   # wdActiveEndAdjustedPageNumber
        else:
            missing.append(n)
    total = d.ComputeStatistics(2)   # wdStatisticPages
    if pdf:
        d.ExportAsFixedFormat(pdf, 17)
    d.Close(0)
finally:
    word.Quit()
json.dump(res, open(out, 'w'), indent=0)
print('pages total', total, '| bookmarks', len(res), '| missing', missing[:5])
first = res.get(names[0]); last = max(res.values()) if res else None
print('chapter 1 starts on printed page', first, '| last numbered page about', last)
