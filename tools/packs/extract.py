# Extract dialogue lines (speaker, text, scene) from the fan transcripts.
# Usage: python3 -I extract.py ds|sm2|sm1|mm|hl <src dir> <out.jsonl>
#   hl: <src dir> holds Hogwarts Legacy Wiki API responses (action=query&prop=revisions&rvslots=main&formatversion=2).
# sm1 = Marvel's Spider-Man (Remastered), mm = Marvel's Spider-Man: Miles Morales; same Fandom wiki layout as sm2
# (script.json, menu.json from the MediaWiki API), plus "'''Name''' ''(note)'': text" and plain "Name: text" lines.
import json, re, sys, html

game, src, out = sys.argv[1:4]
rows = []


def clean(t):
    t = re.sub(r"\[[^\]]*\]", " ", t)          # [stage directions]
    t = re.sub(r"\([^)]*\)", " ", t)           # (chuckles), (phone)
    t = t.replace(" ", " ")
    t = re.sub(r"\s+", " ", t).strip()
    t = re.sub(r"^[-–—]\s*", "", t)
    return t


def wiki_inline(t):
    t = re.sub(r"<ref[^>]*>.*?</ref>|<ref[^>]*/>", "", t)
    t = re.sub(r"<br\s*/?>", " ", t)
    t = re.sub(r"<[^>]+>", "", t)
    t = re.sub(r"\{\{[^{}]*\}\}", "", t)
    t = re.sub(r"\[\[(?:[^\]|]*\|)?([^\]]*)\]\]", r"\1", t)
    t = t.replace("'''", "").replace("''", "")
    return html.unescape(t)


if game == "ds":
    scene = ""
    for raw in open(f"{src}/lines.txt", encoding="utf-8-sig"):
        raw = raw.strip()
        if raw.startswith("=="):
            scene = raw.strip("= ")
            continue
        m = re.match(r"^([A-Z][\w’'.\- ]{0,40}?):\s+(.+)$", raw)
        if not m:
            continue
        speaker, text = m.group(1).strip(), clean(m.group(2))
        if len(speaker.split()) > 4 or not re.search(r"[A-Za-z]", text):
            continue
        rows.append({"speaker": speaker, "text": text, "scene": scene})
elif game in ("sm2", "sm1", "mm"):
    for name in ("script", "menu"):
        w = json.load(open(f"{src}/{name}.json", encoding="utf-8-sig"))["parse"]["wikitext"]["*"]
        scene = ""
        for raw in w.split("\n"):
            raw = raw.strip()
            h = re.match(r"^=+\s*(.*?)\s*=+$", raw)
            if h:
                scene = wiki_inline(h.group(1)).strip()
                continue
            if name == "script":
                m = re.match(r"^'''(.+?)'''\s*(?:\(''[^)]*''\)|''\([^)]*\)'')?\s*:\s*(.+)$", raw)
                if not m and game != "sm2":
                    # plain "Miles: text" (Miles Morales script); at most 4 capitalized words, no markup
                    m = re.match(r"^([A-Z][\w.’'\-]*(?: [A-Z0-9][\w.’'\-]*){0,3})\s*:\s+(.+)$", raw)
                if not m:
                    continue
                speaker, text = wiki_inline(m.group(1)).strip(), clean(wiki_inline(m.group(2)))
                # duplicated label typo: "'''Danika Hart''': '''Danika Hart''': ..."
                text = re.sub(r"^" + re.escape(speaker) + r":\s*", "", text)
            else:
                if not raw or raw.startswith(("{", "[[Category", "|", "!")):
                    continue
                speaker, text = "", clean(wiki_inline(raw.lstrip("*:;# ")))
            if not re.search(r"[A-Za-z]", text) or len(text) < 2:
                continue
            rows.append({"speaker": speaker, "text": text, "scene": scene})
elif game == "hl":
    # Hogwarts Legacy Wiki (Fandom) MediaWiki API yanıtları (action=query&prop=revisions, formatversion=2):
    # oyun içi metin italik satırlardadır (görev hedefleri ve sonuçları, eşya/yetenek açıklamaları, Saha Rehberi
    # sayfaları, mektuplar); wiki yazarlarının metni (Notes, Trivia, Gallery) alınmaz. Sayfa adları da oyundaki addır.
    import glob
    keep = {"description", "text", "objectives", "objective", "conclusion", "owl post", "part 1", "part 2",
            "collections text", "resource text", "in-game description", "potting station text", "upgrades"}
    seen = set()

    def add(text, scene):
        text = clean(wiki_inline(text)).strip(" \"“”")
        if not re.search(r"[A-Za-z]", text) or len(text) < 2 or text in seen:
            return
        seen.add(text)
        rows.append({"speaker": "", "text": text, "scene": scene})

    for f in sorted(glob.glob(f"{src}/*.json")):
        for page in json.load(open(f, encoding="utf-8-sig"))["query"]["pages"]:
            title = page.get("title", "")
            w = page.get("revisions", [{}])[0].get("slots", {}).get("main", {}).get("content", "")
            if not w or w.lstrip().upper().startswith("#REDIRECT"):
                continue
            add(re.sub(r"\s*\([^)]*\)$", "", title), title)
            section = ""
            for raw in w.split("\n"):
                raw = raw.strip()
                h = re.match(r"^=+\s*(.*?)\s*=+$", raw)
                if h:
                    section = re.sub(r"<[^>]*>", "", h.group(1)).strip().lower()
                    continue
                if section not in keep:
                    continue
                body = raw.lstrip(":*# ").strip()
                if body.startswith("''"):
                    add(body, title)
                elif raw.startswith("*") and section.startswith("objective") and "[[#" not in body:
                    add(re.sub(r"<br\s*/?>.*$", "", body), title)

with open(out, "w", encoding="utf-8") as f:
    for r in rows:
        f.write(json.dumps(r, ensure_ascii=False) + "\n")
print(game, len(rows), "lines,", sum(len(r["text"].split()) for r in rows), "words")
