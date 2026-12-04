"""Regenerates resources/assets/jeiforvs/lang/en.json from the L.T("...") / L.F("...") strings in src/.

Run after adding or changing user-visible text:  python tools/gen_lang.py
Keys must match JeiForVS.L.Key in src/L.cs (a few words of the text + FNV-1a hash).
Other languages: copy en.json to e.g. de.json and translate the values; keep the keys and the {0} placeholders.
"""
import json
import pathlib
import re

ROOT = pathlib.Path(__file__).resolve().parent.parent
BS = chr(92)
LITERAL = re.compile(r'L\.[TF]\("((?:[^"' + BS + BS + r']|' + BS + BS + r'.)*)"')
CATEGORIES = re.compile(r'CategoryOrder\s*=\s*\{([^}]*)\}', re.S)


def unescape(s):
    out, i = [], 0
    while i < len(s):
        if s[i] == BS and i + 1 < len(s):
            c = s[i + 1]
            out.append({'n': '\n', 't': '\t', '"': '"', BS: BS}.get(c, c))
            i += 2
        else:
            out.append(s[i])
            i += 1
    return ''.join(out)


def key(english):
    h = 2166136261
    for ch in english:
        h ^= ord(ch)
        h = (h * 16777619) & 0xFFFFFFFF
    words, cur = [], ''
    for ch in english.lower():
        if 'a' <= ch <= 'z' or '0' <= ch <= '9':
            cur += ch
            continue
        if cur and len(words) < 6:
            words.append(cur)
        cur = ''
    if cur and len(words) < 6:
        words.append(cur)
    return '-'.join(words) + '-' + format(h, '08x')


def main():
    texts = set()
    for cs in sorted((ROOT / 'src').glob('*.cs')):
        src = cs.read_text(encoding='utf-8')
        texts.update(unescape(m) for m in LITERAL.findall(src))
        for block in CATEGORIES.findall(src):  # recipe category names, translated for display by L.Cat
            texts.update(re.findall(r'"([^"]+)"', block))
    data = {key(t): t for t in sorted(texts)}
    out = ROOT / 'resources' / 'assets' / 'jeiforvs' / 'lang' / 'en.json'
    out.parent.mkdir(parents=True, exist_ok=True)
    out.write_text(json.dumps(data, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')
    print(f'{len(data)} strings written to {out.relative_to(ROOT)}')


if __name__ == '__main__':
    main()
