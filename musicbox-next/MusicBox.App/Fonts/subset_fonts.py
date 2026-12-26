"""Rebuild the MusicBox Rounded and MusicBox Latin UI subsets with fontTools.

MusicBox Latin holds only letters, digits and symbols. It leads the family list so that
Chinese falls through to 幼圆. Run without arguments to rebuild just that pair.
MusicBoxRounded-Bold.ttf is only the source for the bold Latin face and is not embedded.

Pass the directory containing the extracted ResourceHanRoundedCN Medium/Bold
TTFs from https://github.com/CyanoHao/Resource-Han-Rounded/releases/tag/v0.990
Archive RHR-CN-0.990.7z SHA256 e7005f7b4a7a0b8352d32c4a1358ff47564eb73be7fdb2db00d9f792755e9dc7
License in ../ThirdParty/ResourceHanRounded.OFL.txt. Not needed at build time.
"""
from pathlib import Path
import sys
from fontTools import subset
from fontTools.ttLib import TTFont

out = Path(__file__).resolve().parent
# Level 1 GB 2312 for user titles, plus the app's own strings and punctuation.
chars = {ord(bytes([row, col]).decode("gb2312"))
         for row in range(0xB0, 0xD8) for col in range(0xA1, 0xFF)
         if row != 0xD7 or col <= 0xF9}
for folder in ("MusicBox.App", "MusicBox.Core", "MusicBox.Midi", "MusicBox.Audio"):
    for source in sorted((out.parents[1] / folder).iterdir()):
        if source.suffix in {".cs", ".xaml"}:
            chars.update(map(ord, source.read_text(encoding="utf-8-sig")))
chars.update(range(32, 256))
chars.update(range(0x3000, 0x3040))
chars.update(range(0xFF01, 0xFF61))



def save(source, chars, family, stem, style):
    font = TTFont(source, recalcTimestamp=False)
    opts = subset.Options()
    opts.name_IDs = ["*"]
    opts.name_languages = [0x409]
    small = subset.Subsetter(options=opts)
    small.populate(unicodes=chars)
    small.subset(font)
    for key, value in {1: family, 2: style, 3: f"{family} {style} 0.990",
                       4: f"{family} {style}", 6: f"{stem}-{style}",
                       16: family, 17: style}.items():
        font["name"].setName(value, key, 3, 1, 0x409)
    font.save(out / f"{stem}-{style}.ttf")
    print(family, style, len(font.getBestCmap()))


for style in ("Medium", "Bold"):
    rounded = out / f"MusicBoxRounded-{style}.ttf"
    if len(sys.argv) > 1:
        save(Path(sys.argv[1]) / f"ResourceHanRoundedCN-{style}.ttf", chars, "MusicBox Rounded", "MusicBoxRounded", style)
    # Chinese quotes and dashes keep the full width of the Chinese face.
    latin = {c for c in TTFont(rounded).getBestCmap() if c < 0x3000} - set(map(ord, "—“”‘’"))
    save(rounded, latin, "MusicBox Latin", "MusicBoxLatin", style)
