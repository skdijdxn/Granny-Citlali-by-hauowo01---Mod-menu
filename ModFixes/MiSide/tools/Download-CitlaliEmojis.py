"""Download all official Genshin Impact Citlali Paimon's Paintings emojis locally into
F:\\Granny\\ModFixes\\MiSide\\assets\\citlali-emojis for 100% offline use in-game."""
import json
import urllib.parse
import urllib.request
from pathlib import Path
from PIL import Image

OUT = Path(r"F:\Granny\ModFixes\MiSide\assets\citlali-emojis")
OUT.mkdir(parents=True, exist_ok=True)


def fetch_json(url: str):
    req = urllib.request.Request(url, headers={"User-Agent": "Mozilla/5.0 (Windows NT 10.0; Win64; x64)"})
    with urllib.request.urlopen(req, timeout=25) as resp:
        return json.loads(resp.read().decode("utf-8"))


def main():
    titles = set()
    for q in ("Icon Emoji Citlali", "Paimon Paintings Citlali", "Sticker Citlali", "Citlali Emoji"):
        url = (
            "https://genshin-impact.fandom.com/api.php?action=query&list=search&srsearch="
            + urllib.parse.quote(q)
            + "&srnamespace=6&srlimit=100&format=json"
        )
        d = fetch_json(url)
        for x in d.get("query", {}).get("search", []):
            t = x["title"]
            tl = t.lower()
            if "citlali" in tl and ("emoji" in tl or "paimon" in tl or "sticker" in tl):
                # Exclude full set contact-sheet collages
                if "set " in tl and "icon emoji" not in tl:
                    continue
                titles.add(t)

    titles = sorted(titles)
    print(f"Found {len(titles)} Citlali emoji file titles:")
    for t in titles:
        print(" ", t)

    downloaded = []
    for i in range(0, len(titles), 25):
        batch = "|".join(titles[i:i + 25])
        url = (
            "https://genshin-impact.fandom.com/api.php?action=query&titles="
            + urllib.parse.quote(batch)
            + "&prop=imageinfo&iiprop=url|size&format=json"
        )
        d = fetch_json(url)
        for page in d.get("query", {}).get("pages", {}).values():
            t = page.get("title", "")
            ii = page.get("imageinfo")
            if not ii:
                continue
            img_url = ii[0]["url"]
            safe = t.replace("File:", "").replace(" ", "_").replace("'", "")
            dst = OUT / safe
            req = urllib.request.Request(img_url, headers={"User-Agent": "Mozilla/5.0"})
            with urllib.request.urlopen(req, timeout=30) as resp:
                raw = resp.read()
            dst.write_bytes(raw)
            im = Image.open(dst).convert("RGBA")
            print(f"  Downloaded {dst.name}: {im.width}x{im.height} ({len(raw):,} bytes)")
            downloaded.append(dst.name)

    print(f"TOTAL DOWNLOADED: {len(downloaded)} emojis into {OUT}")


if __name__ == "__main__":
    main()
