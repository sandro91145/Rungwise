"""Checks docs/BUGS.md, counts its bugs by week found, and writes the numbers into docs/road-to-1.0.html (const BUGS)."""
import datetime, json, os, re, sys

ROOT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "docs")
LEVELS = ["serious", "annoying", "small"]
day = datetime.date.fromisoformat


def read():
    bugs, errors = [], []
    with open(os.path.join(ROOT, "BUGS.md"), encoding="utf-8") as f:
        for line in f:
            if not re.match(r"\| *\d+ *\|", line):
                continue
            c = [x.strip() for x in line.strip().strip("|").split("|")]
            try:
                no, found, fixed, level, by, origin, text, _ = c
                found, fixed = day(found), None if fixed == "open" else day(fixed)
                assert int(no) == len(bugs) + 1, "the numbers do not follow each other"
                assert level in LEVELS and by in ("owner", "VM", "reviewer") and origin in ("old", "new") and text, "an unknown word"
                assert fixed is None or fixed >= found, "fixed before it was found"
                bugs.append((found, fixed, level, by, origin, text))
            except (ValueError, AssertionError) as e:
                errors.append(line.strip()[:90] + " ... " + str(e))
    return bugs, errors


def main():
    bugs, errors = read()
    if errors or not bugs:
        sys.exit("BUGS.md needs a look:\n" + "\n".join(errors or ["no bugs found in it"]))
    monday = lambda d: d - datetime.timedelta(d.weekday())
    first = min(b[0] for b in bugs)
    weeks, w = [], monday(first)
    while w <= monday(max(max(b[0], b[1] or b[0]) for b in bugs)):
        mine = [b for b in bugs if monday(b[0]) == w]
        weeks.append({"from": max(w, first).isoformat(), "to": (w + datetime.timedelta(6)).isoformat(),
                      "found": [sum(b[2] == s for b in mine) for s in LEVELS],
                      "new": sum(b[4] == "new" for b in mine), "owner": sum(b[3] == "owner" for b in mine),
                      "fixed": sum(b[1] is not None and monday(b[1]) == w for b in bugs)})
        w += datetime.timedelta(7)
    data = {"weeks": weeks, "open": [[b[2], b[5]] for s in LEVELS for b in bugs if b[1] is None and b[2] == s], "total": len(bugs)}
    page = os.path.join(ROOT, "road-to-1.0.html")
    with open(page, encoding="utf-8", newline="") as f:
        html = f.read()
    line = "const BUGS=" + json.dumps(data, ensure_ascii=False).replace("<", "\\u003c") + ";"
    html, n = re.subn(r"const BUGS=.*?;(?=\r?\n)", lambda _: line, html)
    if n != 1:
        sys.exit("The road page has no single 'const BUGS=...;' line; nothing was written.")
    with open(page, "w", encoding="utf-8", newline="") as f:
        f.write(html)
    for x in weeks:
        print(x["from"], "to", x["to"], dict(zip(LEVELS, x["found"])), "new", x["new"], "owner", x["owner"], "fixed", x["fixed"])
    print(len(bugs), "bugs,", len(data["open"]), "open")
    days = re.search(r"const ABILITY=\{days:\[(.*?)\]", html)
    if days and (datetime.date.today() - day(days.group(1).split(",")[-1].strip('" '))).days >= 7:
        print("The estimates of what Claude can do (const ABILITY on the road page) are a week old: look at them again (reviewer).")


if __name__ == "__main__":
    main()
