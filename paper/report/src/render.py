"""render.py in.docx out_dir [dpi] [first last] -> PDF via Word COM, then PNG pages via PyMuPDF."""
import sys, os, win32com.client, fitz, pythoncom
src = os.path.abspath(sys.argv[1]); out = os.path.abspath(sys.argv[2]); os.makedirs(out, exist_ok=True)
dpi = int(sys.argv[3]) if len(sys.argv) > 3 else 60
pdf = os.path.join(out, os.path.splitext(os.path.basename(src))[0] + '.pdf')
pythoncom.CoInitialize()
word = win32com.client.DispatchEx('Word.Application'); word.Visible = False; word.DisplayAlerts = 0
try:
    d = word.Documents.Open(src, ReadOnly=True, AddToRecentFiles=False)
    d.ExportAsFixedFormat(pdf, 17)
    d.Close(0)
finally:
    word.Quit()
doc = fitz.open(pdf); print('pages', doc.page_count)
a = int(sys.argv[4]) if len(sys.argv) > 4 else 1; b = int(sys.argv[5]) if len(sys.argv) > 5 else doc.page_count
for i in range(a - 1, min(b, doc.page_count)):
    doc[i].get_pixmap(dpi=dpi).save(os.path.join(out, 'p%03d.png' % (i + 1)))
