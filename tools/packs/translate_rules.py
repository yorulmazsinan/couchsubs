# SPDX-License-Identifier: AGPL-3.0-only
"""Shared game glossaries and translation rules for offline pack tooling."""

GLOSSARY = {
    "ds": """Game: DEATH STRANDING (Director's Cut), Kojima Productions. Keep these Turkish terms (same as our Death Stranding 2 pack):
Timefall = zaman yağmuru; the Beach = Sahil; chiral = kiral; chiralium = kiralyum; Chiral Network = Kiral Ağ;
BT / BTs = BT / BT'ler; BB = BB; Bridges, UCA, DOOMS, Homo Demens, Death Stranding, Odradek, MULE(s), Fragile Express,
Knot City names (Capital Knot City, Port Knot City, Lake Knot City, Edge Knot City), Q-pid stay as is;
cryptobiote = kriptobiyot; porter = taşıyıcı; voidout = boşluk patlaması; repatriate = geri dönen;
Extinction Entity = Yok Oluş Varlığı; Last Stranding = Son Stranding; hologram = hologram; terminal = terminal;
delivery = teslimat; cargo = kargo. Character names stay as is (Sam, Lou, Bridget, Amelie, Die-Hardman, Deadman,
Heartman, Mama, Lockne, Higgs, Cliff/Clifford Unger, Fragile, Igor)."""
    ,
    "sm2": """Game: Marvel's Spider-Man 2 (Insomniac Games). Keep names as is (Peter, Miles, MJ, Harry, Ganke, Hailey,
Rio, Yuri, Kraven, Venom, Scream, Wraith, Spider-Man, Spidey, J. Jonah Jameson, Danika, Martin Li, Dr. Connors).
Terms: symbiote = simbiyot; Hunters = Avcılar; Lizard = Kertenkele; Sandman = Kum Adam; Mister Negative = Bay Negatif;
Black Cat = Kara Kedi; Flame = Alev; the suit = kostüm; web/webs = ağ; web-shooters = ağ atıcılar; Spider-Sense = Örümcek Hissi;
Brooklyn Visions (Academy), Emily-May Foundation (EMF), F.E.A.S.T., Oscorp, Daily Bugle, Harlem, Queens, Manhattan stay as is."""
    ,
    # Same universe and terms as sm2 (Marvel's Spider-Man 2 pack).
    "sm1": """Game: Marvel's Spider-Man (2018) / Marvel's Spider-Man Remastered (Insomniac Games). Keep names as is (Peter,
Peter Parker, MJ, Mary Jane, Aunt May, Miles, Yuri, Captain Watanabe, Otto, Dr. Octavius, Doc Ock, Norman Osborn,
Martin Li, Felicia, Silver Sable, Fisk, Kingpin, Hammerhead, Tombstone, Taskmaster, Screwball, Shocker, Electro,
Jefferson Davis, J. Jonah Jameson, Spider-Man, Spidey). Terms (as in our Marvel's Spider-Man 2 pack): Doctor Octopus =
Doktor Ahtapot; Mister Negative = Bay Negatif; Inner Demons = İç Şeytanlar; Devil's Breath = Şeytan'ın Nefesi;
Sinister Six = Uğursuz Altılı; Black Cat = Kara Kedi; Rhino = Gergedan; Scorpion = Akrep; Vulture = Akbaba;
Lizard = Kertenkele; the suit = kostüm; web/webs = ağ; web-shooters = ağ atıcılar; Spider-Sense = Örümcek Hissi;
Spider-Bot = Örümcek Robot; Sable, Sable International, Oscorp, Daily Bugle, F.E.A.S.T., Raft, Ryker's, Harlem,
Queens, Manhattan stay as is."""
    ,
    "mm": """Game: Marvel's Spider-Man: Miles Morales (Insomniac Games). Keep names as is (Miles, Miles Morales, Ganke,
Rio, Phin, Phin Mason, Rick Mason, Aaron, Uncle Aaron, Peter, Simon Krieger, Danika, Hailey, Tinkerer, Prowler, Teo,
Captain Watanabe, J. Jonah Jameson, Spider-Man, Spidey). Terms (as in our Marvel's Spider-Man 2 pack): Venom (Miles's
bio-electric power) = Venom; Venom Punch/Jump/Smash keep "Venom" + Turkish (Venom Yumruğu); camouflage = kamuflaj;
Rhino = Gergedan; Underground = Underground (gang); Roxxon, Nuform, Roxxon Energy Corp, Brooklyn Visions (Academy),
F.E.A.S.T., Harlem, Daily Bugle stay as is; the suit = kostüm; web/webs = ağ; web-shooters = ağ atıcılar;
Spider-Sense = Örümcek Hissi; Friendly Neighborhood Spider-Man app = Dost Canlısı Komşu Örümcek Adam uygulaması."""
}

RULES = """Rules:
- Natural spoken Turkish, the way a professional Turkish subtitle translator would write it; match the tone and register
  (casual banter stays casual; use "sen" between friends, family and enemies; "siz" only for formal/respectful address).
- Translate every sentence separately: each numbered sentence gets its own Turkish sentence that stands on its own,
  because the game may show it alone on screen. Never move meaning between sentences; never merge or skip one.
- Keep profanity and insults at the same strength (fuck = siktir/amına koyayım etc., shit = siktir/bok, damn = lanet olsun/kahretsin).
  Do not soften and do not intensify. Never censor, mask with asterisks or swap in a euphemism ("pislik", "korkak",
  "kanka", "lanet olası" for a strong word): asshole = göt herif/şerefsiz/orospu çocuğu, bitch = orospu/kaltak,
  pussy = amcık (also when it means coward), whore = orospu, slut = sürtük, prick = yarak kafalı, ass = göt/kıç,
  the n-word ("nigga") as street address = "lan piç"/"piç", about others = "o piç"/"piçler" (never "kanka", never dropped).
- Keep punctuation style (…, ?!, quotes, em dashes). Keep numbers. No English words left unless they are names or listed terms.
- Interjections and sounds (Ugh, Huh, Hmm, Ah) get a Turkish equivalent or stay as a sound (Ah, Hı, Hmm).
- Output only the requested JSON."""
