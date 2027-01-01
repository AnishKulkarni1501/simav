"""In ch8_end.py, a single backslash before a newline inside a ''' string is a Python line
continuation, which joined the shell commands back into one line. Double it so the string keeps
a literal backslash at the end of the line."""
import io
BS = chr(92)
p = 'ch8_end.py'
s = io.open(p, encoding='utf8').read()
old = ' ' + BS + '\n    '
new = ' ' + BS + BS + '\n    '
n = s.count(old) - s.count(' ' + BS + BS + '\n    ')
s = s.replace(' ' + BS + BS + '\n    ', '\0KEEP\0').replace(old, new).replace('\0KEEP\0', new)
io.open(p, 'w', encoding='utf8').write(s)
print('fixed', n, 'continuations')
