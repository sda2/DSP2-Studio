"""Minimal Markdown -> HTML for the offline manual (headings, paragraphs, lists, tables,
code blocks, block quotes, bold/italic/code, links, images). No external packages.

    python tools/md2html.py docs        converts every docs/*.md next to itself
"""
import html
import re
import sys
from pathlib import Path

CSS = """
body{font:15px/1.55 'Segoe UI',system-ui,sans-serif;max-width:980px;margin:32px auto;padding:0 24px;color:#1d2128;background:#fff}
h1,h2,h3,h4{line-height:1.25;margin:1.6em 0 .5em}h1{font-size:2em;border-bottom:3px solid #3fa7ff;padding-bottom:.25em}
h2{font-size:1.45em;border-bottom:1px solid #dde1e7;padding-bottom:.2em}h3{font-size:1.15em}
code{font:13px Consolas,monospace;background:#f1f3f6;padding:1px 4px;border-radius:3px}
pre{background:#1e2128;color:#e6e9ee;padding:12px 14px;border-radius:6px;overflow:auto}pre code{background:none;color:inherit;padding:0}
table{border-collapse:collapse;margin:1em 0;font-size:14px}th,td{border:1px solid #d6dbe2;padding:5px 9px;vertical-align:top}th{background:#f1f3f6;text-align:left}
img{max-width:100%;border:1px solid #d6dbe2;border-radius:4px}blockquote{margin:1em 0;padding:.4em 1em;border-left:4px solid #ff7a59;background:#fff6f2}
a{color:#0a6fd1}hr{border:0;border-top:1px solid #dde1e7;margin:2em 0}
"""


def inline(t: str) -> str:
    codes = []

    def keep(m):
        codes.append('<code>' + html.escape(m.group(1)) + '</code>')
        return f'\x00{len(codes) - 1}\x00'

    t = re.sub(r'`([^`]+)`', keep, t)
    t = html.escape(t, quote=False)
    t = re.sub(r'!\[([^\]]*)\]\(([^)\s]+)\)', r'<img src="\2" alt="\1">', t)

    def link(m):
        href = m.group(2)
        if href.endswith('.md') or '.md#' in href:
            href = href.replace('.md', '.html')
        return f'<a href="{href}">{m.group(1)}</a>'

    t = re.sub(r'\[([^\]]+)\]\(([^)\s]+)\)', link, t)
    t = re.sub(r'\*\*(.+?)\*\*', r'<strong>\1</strong>', t)
    t = re.sub(r'(?<![\w*])\*(?!\s)(.+?)(?<!\s)\*(?![\w*])', r'<em>\1</em>', t)
    return re.sub('\x00(\\d+)\x00', lambda m: codes[int(m.group(1))], t)


def convert(md: str) -> str:
    lines, out, i = md.split('\n'), [], 0
    title = None
    while i < len(lines):
        l = lines[i]
        if l.startswith('```'):
            j = i + 1
            while j < len(lines) and not lines[j].startswith('```'):
                j += 1
            out.append('<pre><code>' + html.escape('\n'.join(lines[i + 1:j])) + '</code></pre>')
            i = j + 1
            continue
        m = re.match(r'(#{1,4})\s+(.*)', l)
        if m:
            n, text = len(m.group(1)), m.group(2).strip()
            title = title or text
            anchor = re.sub(r'[^\w\- ]', '', text.lower()).strip().replace(' ', '-')
            out.append(f'<h{n} id="{anchor}">{inline(text)}</h{n}>')
            i += 1
            continue
        if re.match(r'\s*(-{3,}|\*{3,})\s*$', l):
            out.append('<hr>')
            i += 1
            continue
        if l.startswith('|') and i + 1 < len(lines) and re.match(r'\|\s*:?-', lines[i + 1]):
            cells = lambda s: [c.strip().replace('\\|', '|') for c in re.split(r'(?<!\\)\|', s.strip().strip('|'))]
            out.append('<table><tr>' + ''.join(f'<th>{inline(c)}</th>' for c in cells(l)) + '</tr>')
            i += 2
            while i < len(lines) and lines[i].startswith('|'):
                out.append('<tr>' + ''.join(f'<td>{inline(c)}</td>' for c in cells(lines[i])) + '</tr>')
                i += 1
            out.append('</table>')
            continue
        if l.startswith('>'):
            buf = []
            while i < len(lines) and lines[i].startswith('>'):
                buf.append(lines[i][1:].strip())
                i += 1
            out.append('<blockquote><p>' + inline(' '.join(buf)) + '</p></blockquote>')
            continue
        m = re.match(r'(\s*)([-*]|\d+\.)\s+(.*)', l)
        if m:
            tag = 'ol' if m.group(2)[0].isdigit() else 'ul'
            out.append(f'<{tag}>')
            while i < len(lines):
                m = re.match(r'(\s*)([-*]|\d+\.)\s+(.*)', lines[i])
                if not m:
                    break
                item = [m.group(3)]
                i += 1
                while i < len(lines) and lines[i].startswith('  ') and not re.match(r'\s*([-*]|\d+\.)\s', lines[i]):
                    item.append(lines[i].strip())
                    i += 1
                cls = ' style="margin-left:1.5em"' if len(m.group(1)) >= 2 else ''
                out.append(f'<li{cls}>' + inline(' '.join(item)) + '</li>')
            out.append(f'</{tag}>')
            continue
        if not l.strip():
            i += 1
            continue
        buf = []
        while i < len(lines) and lines[i].strip() and not re.match(r'(#{1,4}\s|```|\||>|\s*([-*]|\d+\.)\s)', lines[i]):
            buf.append(lines[i].strip())
            i += 1
        out.append('<p>' + inline(' '.join(buf)) + '</p>')
    body = '\n'.join(out)
    return (f'<!DOCTYPE html>\n<html lang="en"><head><meta charset="utf-8"><title>{html.escape(title or "DSP2-Studio")}</title>'
            f'<style>{CSS}</style></head><body>\n{body}\n</body></html>\n')


def main():
    folder = Path(sys.argv[1] if len(sys.argv) > 1 else 'docs')
    for md in sorted(folder.glob('*.md')):
        md.with_suffix('.html').write_text(convert(md.read_text(encoding='utf-8')), encoding='utf-8')
        print(md.with_suffix('.html'))


if __name__ == '__main__':
    main()
