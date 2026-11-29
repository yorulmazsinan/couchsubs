# Extract dialogue lines (speaker, text, scene) from the fan transcripts.
# Usage: python3 -I extract.py ds|sm2|sm1|mm|hl|aco|acod|acv|mw2|mw3|mw4|bo6|re4|rev|re2|re3 <src dir> <out.jsonl>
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

elif game in ("aco", "acod", "acv"):
    # Assassin's Creed Wiki (Fandom) MediaWiki API yanıtları (action=query&prop=revisions|categories,
    # formatversion=2), <src dir> altında (alt klasörler dahil): oyunun görev sayfaları ("Memories of Bayek /
    # Kassandra / Eivor Varinsdottir" kategorileri) ve "Floating conversations", "21st century conversations".
    # Alınanlar: "Dialogue" bölümündeki konuşmacı satırları (*'''Ad:''' ''metin''), seçim etiketleri
    # (|-|Seçim=; koşul notları alınmaz), oyun içi notlar ({{IUNote |Title= |Text=}}) ve bilgi kutusundaki oyun içi
    # görev açıklaması. Wiki yazarlarının anlatımı (konuşmacısız satırlar), sahne yönergeleri ([..], (..)) atılır.
    # Satırda "main": ana hikâye görevi mi (bilgi kutusu "type = Main…").
    import glob
    APPEAR = {"aco": "Assassin's Creed: Origins", "acod": "Assassin's Creed: Odyssey",
              "acv": "Assassin's Creed: Valhalla"}[game]
    FLOAT = {"aco": {"Bayek"}, "acod": {"Kassandra"}, "acv": {"Eivor Varinsdottir"}}[game]
    seen = set()

    def add(speaker, text, scene, main):
        text = clean(wiki_inline(text)).strip(" \"“”")
        if not re.search(r"[A-Za-z]", text) or len(text) < 2:
            return
        if (speaker, text) in seen:
            return
        seen.add((speaker, text))
        rows.append({"speaker": speaker, "text": text, "scene": scene, "main": main})

    def choice(label):
        label = label.strip()
        if re.match(r"(?i)^(if |\(|condition|alternative|option \d|choice \d|romance$|refuse|accept)", label) or \
                re.search(r"(?i)\b(chose|chosen|was killed|was spared|already|did not|didn't|has been|had been)\b",
                          label):
            return None
        return label if re.search(r"[A-Za-z]", label) else None

    def dialogue(body, scene, main):
        note = False
        last = ""
        for raw in body.split("\n"):
            raw = raw.strip()
            if not raw or raw.startswith(("[[File:", "[[Image:")):
                continue
            if raw.startswith("{{IUNote"):
                note = True
                raw = raw[len("{{IUNote"):].strip()
            if note:
                f = re.match(r"^\|\s*(title|text)\s*=\s*(.*?)(\}\})?$", raw, re.I)
                if f:
                    for part in re.split(r"<br\s*/?>", f.group(2)):
                        add("", part, scene, main)
                if raw.endswith("}}"):
                    note = False
                continue
            t = re.match(r"^(?:\|-\||\{\{!\}\}-\{\{!\}\})\s*(.+?)\s*=\s*$", raw)
            if t:
                label = choice(wiki_inline(t.group(1)))
                if label:
                    add("", label, scene, main)
                continue
            m = re.match(r"^[*:]+\s*'''(.+?)'''\s*:?\s*(.*)$", raw)
            if m:
                speaker = wiki_inline(m.group(1)).strip().rstrip(":").strip()
                if not speaker or len(speaker.split()) > 6:
                    continue
                last = speaker
                add(speaker, m.group(2), scene, main)
            elif re.match(r"^:+\s*''[^']", raw) and last:
                add(last, raw.lstrip(": "), scene, main)

    for f in sorted(glob.glob(f"{src}/**/*.json", recursive=True)):
        for page in json.load(open(f, encoding="utf-8-sig")).get("query", {}).get("pages", []):
            title = page.get("title", "")
            w = page.get("revisions", [{}])[0].get("slots", {}).get("main", {}).get("content", "")
            if not w or w.lstrip().upper().startswith("#REDIRECT"):
                continue
            if title in ("Floating conversations", "21st century conversations"):
                parts = re.split(r"^==([^=].*?)==\s*$", w, flags=re.M)
                for i in range(1, len(parts), 2):
                    head = wiki_inline(parts[i]).strip()
                    if head in FLOAT or head == APPEAR:
                        dialogue(parts[i + 1], title, False)
                continue
            box = re.search(r"\|\s*appearance\s*=\s*([^\n]*)", w)
            if not box or APPEAR not in wiki_inline(box.group(1)):
                continue
            kind = re.search(r"\|\s*type\s*=\s*([^\n]*)", w)
            main = bool(kind and wiki_inline(kind.group(1)).strip().lower().startswith("main"))
            desc = re.search(r"\|\s*description\s*=\s*''(.+?)''\s*$", w, re.M)
            if desc:
                add("", desc.group(1), title, main)
            d = re.search(r"^==\s*Dialogue\s*==\s*$(.*?)(?=^==[^=]|\Z)", w, re.M | re.S)
            if d:
                dialogue(d.group(1), title, main)

elif game in ("mw2", "mw3", "mw4", "bo6", "re4", "rev", "re2", "re3"):
    # Call of Duty Wiki görev "/Transcript" sayfaları (mw2 = Modern Warfare II (2022), mw3 = Modern Warfare III,
    # mw4 = Modern Warfare 4, bo6 = Black Ops 6) ve Resident Evil Wiki (re4 = Resident Evil 4 (2023),
    # rev = Resident Evil Village + Shadows of Rose, re2 / re3 = 2019 / 2020 remake'leri): MediaWiki API yanıtları
    # (action=query&prop=revisions|categories, formatversion=2), <src dir> altında. Alınanlar: konuşmacı satırları
    # ('''Ad''': metin, '''Ad:''' metin, [[bağlantı|'''Ad''']]: metin), diyalog seçimleri (tabber etiketleri),
    # RE'de dökümdeki düz satırlar (oyun içi belgeler, satıcı) ve belge sayfalarının "Official localisation" metni
    # (<poem>). İtalik yabancı dil satırında parantez içindeki İngilizce alınır. Sahne yönergeleri (italik satırlar,
    # [..], (..)) ve wiki anlatımı atılır. "main": döküm satırı (belge sayfaları False).
    import glob
    seen = set()
    SPANISH = set("el la los las de que y en un una es por para con no se su mi te lo le del al muy pero como "
                  "qué más está este esta señor oh".split())

    def add(speaker, text, scene, main):
        text = re.sub(r"''(.+?)''\s*\(([^()]+)\)", r"\2", text)   # ''yabancı'' (English)
        # aynı satıra yapışmış tabber kalıntısı ("…{{Tabber2|Seçim|…", "…|Dialogue 2|If …") atılır
        text = re.split(r"\{\{|\|", wiki_inline(text))[0]
        for part in re.split(r";\s+", clean(text)):
            part = part.strip(" \"“”")
            if not re.search(r"[A-Za-z]", part) or len(part) < 2 or "¿" in part or "¡" in part:
                continue
            words = re.findall(r"[a-záéíóúñ]+", part.lower())
            if len(words) >= 4 and sum(w in SPANISH for w in words) / len(words) > 0.3:
                continue
            if (speaker, part) in seen:
                continue
            seen.add((speaker, part))
            rows.append({"speaker": speaker, "text": part, "scene": scene, "main": main})

    def speaker_line(raw):
        m = re.match(r"^((?:'''|\[\[).{0,90}?)(?::'''|''':|\]\]:)\s*(.*)$", raw)
        if not m:
            return None
        speaker = wiki_inline(m.group(1)).strip().strip(":").strip()
        speaker = re.sub(r"\s*\([^)]*\)$", "", speaker)
        if not speaker or len(speaker.split()) > 5 or "[" in speaker:
            return None
        return speaker, m.group(2)

    def transcript(w, title, plain):
        scene = title
        for raw in w.split("\n"):
            raw = raw.strip()
            h = re.match(r"^=+\s*(.*?)\s*=+$", raw)
            if h:
                scene = f"{title} · {wiki_inline(h.group(1)).strip()}"
                continue
            raw = re.sub(r"^(?:\}\}|</?tabber>)+", "", raw).strip()
            if not raw or raw.startswith(("[[File:", "[[Image:", "[[Category", "{{", "<")):
                continue
            label = None
            m = re.match(r"^\|-?\|?([^|'\[{]*?)\|(?=''')", raw)     # |Seçim|'''Ad''': ...
            if m:
                label, raw = m.group(1), raw[m.end():]
            elif raw.startswith("|"):
                body = raw.lstrip("|-").strip()
                if body.startswith(("'''", "[[")):
                    raw = body
                elif re.match(r"^[A-Z][^|=\[\]{}<>']*$", body) and not re.match(
                        r"(?i)^(dialogue|option|choice|if |after|when|refuse|accept)\b", body) and \
                        len(body.split()) <= 25:
                    add("", body, scene, True)     # diyalog seçimi
                    continue
                else:
                    continue
            if label and not re.match(r"(?i)^(dialogue|option|choice)\s*\d*$", label.strip()):
                add("", label, scene, True)
            s = speaker_line(raw)
            if s:
                add(s[0], s[1], scene, True)
            elif plain and not raw.startswith(("''", "[", "|", "!", "*", ":", "-")):
                m = re.match(r"^([A-Z][\w.’'\-]*(?: [A-Z][\w.’'\-]*){0,2}):\s+(.+)$", raw)
                if m:
                    add(m.group(1), m.group(2), scene, True)
                elif raw not in ("[English]", "[Spanish]"):
                    add("", raw, scene, True)

    for f in sorted(glob.glob(f"{src}/**/*.json", recursive=True)):
        for page in json.load(open(f, encoding="utf-8-sig")).get("query", {}).get("pages", []):
            title = page.get("title", "")
            w = page.get("revisions", [{}])[0].get("slots", {}).get("main", {}).get("content", "")
            if not w or w.lstrip().upper().startswith("#REDIRECT"):
                continue
            if title.endswith("/Transcript"):
                transcript(w, title[:-len("/Transcript")], game in ("re4", "rev", "re2", "re3"))
                continue
            # RE belge sayfası: resmî İngilizce metin (Official localisation / ilk <poem>)
            m = re.search(r"Official locali[sz]ation\s*=\s*<poem>(.*?)</poem>", w, re.S) or \
                re.search(r"==\s*Transcript\s*==.*?<poem>(.*?)</poem>", w, re.S)
            if not m:
                continue
            # oyundaki satır kaydırması: noktalamayla bitmeyen satır sonrakiyle birleşir, boş satır paragrafı ayırır
            paras, cur = [], ""
            for line in m.group(1).split("\n"):
                line = line.strip().lstrip(";:").strip()
                if not line or line.startswith(("[[File:", "{{")):
                    if cur:
                        paras.append(cur)
                    cur = ""
                    continue
                if cur and not re.search(r"[.!?:;”\"…)\]]$", wiki_inline(cur)):
                    cur += " " + line
                else:
                    if cur:
                        paras.append(cur)
                    cur = line
            if cur:
                paras.append(cur)
            for para in paras:
                add("", para, title, False)

with open(out, "w", encoding="utf-8") as f:
    for r in rows:
        f.write(json.dumps(r, ensure_ascii=False) + "\n")
print(game, len(rows), "lines,", sum(len(r["text"].split()) for r in rows), "words")
