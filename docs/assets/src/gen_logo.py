# Faithful vector redraw of the 2Solution wordmark: condensed monoline letters with round ends,
# "2" in #FF3B00, "SOLUTION" in #1C76AD (colours sampled from www.2solution.de/images/stories/2Solution.png).
import sys
H, W, SW, GAP = 140, 46, 18, 27      # letter height, width, stroke, gap
R = W / 2                             # corner radius = half width (stadium ends)
top, bot = SW/2 + 4, SW/2 + 4 + H

def letter(ch, x):
    l, r = x, x + W
    mid = (top + bot) / 2
    if ch == '2':
        return f"M{l},{top+R} A{R},{R} 0 0 1 {r},{top+R} L{r},{mid-R*0.6} Q{r},{mid} {(l+r)/2},{mid+R*0.15} Q{l},{mid+R*0.3} {l},{mid+R} L{l},{bot} L{r},{bot}"
    if ch == 'S':
        return f"M{r},{top+R*0.9} A{R},{R} 0 0 0 {l},{top+R} L{l},{mid-R*0.55} Q{l},{mid-R*0.1} {(l+r)/2},{mid} Q{r},{mid+R*0.1} {r},{mid+R*0.55} L{r},{bot-R} A{R},{R} 0 0 1 {l},{bot-R*0.9}"
    if ch == 'O':
        return f"M{l},{top+R} A{R},{R} 0 0 1 {r},{top+R} L{r},{bot-R} A{R},{R} 0 0 1 {l},{bot-R} Z"
    if ch == 'L':
        return f"M{l},{top} L{l},{bot} L{r},{bot}"
    if ch == 'U':
        return f"M{l},{top} L{l},{bot-R} A{R},{R} 0 0 0 {r},{bot-R} L{r},{top}"
    if ch == 'T':
        return f"M{l-4},{top} L{r+4},{top} M{(l+r)/2},{top} L{(l+r)/2},{bot}"
    if ch == 'I':
        return f"M{(l+r)/2},{top} L{(l+r)/2},{bot}"
    if ch == 'N':
        return f"M{l},{bot} L{l},{top+R} A{R},{R} 0 0 1 {r},{top+R} L{r},{bot}"
    raise ValueError(ch)

def advance(ch): return (0 if ch == 'I' else W) + GAP if ch != 'I' else GAP

def build(text_colors, blue, orange, tagline=None, tag_color=None):
    x, parts = 18, []
    for ch in "2SOLUTION":
        if ch == 'I':
            parts.append((ch, letter(ch, x - W/2 + SW/2)))
            x += SW + GAP
        else:
            parts.append((ch, letter(ch, x)))
            x += W + GAP
    width = x - GAP + 18
    height = bot + SW/2 + 4 + (40 if tagline else 0)
    paths = "\n".join(f'  <path d="{d}" stroke="{orange if ch=="2" else blue}"/>' for ch, d in parts)
    tag = f'\n  <text x="{width/2}" y="{bot+SW/2+34}" text-anchor="middle" font-family="Segoe UI, Helvetica, Arial, sans-serif" font-size="26" letter-spacing="6" fill="{tag_color}" stroke="none">{tagline}</text>' if tagline else ""
    return f'''<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 {width:.0f} {height:.0f}" role="img" aria-label="2Solution GmbH">
 <title>2Solution GmbH</title>
 <g fill="none" stroke-width="{SW}" stroke-linecap="round" stroke-linejoin="round">
{paths}{tag}
 </g>
</svg>
'''

out = sys.argv[1]
open(f"{out}/2solution-logo.svg", "w").write(build(None, "#1C76AD", "#FF3B00"))
open(f"{out}/2solution-logo-dark.svg", "w").write(build(None, "#4FA3DC", "#FF5A26"))
