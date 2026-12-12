"""Write the same reference settings to an isolated native capture profile."""
import argparse
import json
from pathlib import Path
import xml.etree.ElementTree as ET


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("destination", type=Path)
    parser.add_argument("--reference", type=Path, default=Path(__file__).resolve().parent.parent
                        / "tools/WinFormsParityCapture/Profiles/reference.settings.json")
    parser.add_argument("--theme", choices=("light", "dark"), default="light")
    parser.add_argument("--merge-lanes", choices=("true", "false"), default="true")
    parser.add_argument("--gray-text", choices=("true", "false"), default="false")
    parser.add_argument("--patch-output", type=Path)
    args = parser.parse_args()

    profile = json.loads(args.reference.read_text(encoding="utf-8-sig"))
    settings = profile["appSettings"].copy()
    ui_font = f'{profile["uiFontFamily"]};{profile["uiFontSizePoints"]};_IC_;0;0'
    fixed_font = f'{profile["fixedFontFamily"]};{profile["fixedFontSizePoints"]};_IC_;0;0'
    settings.update({
        "font": ui_font,
        "commitfont": ui_font,
        "difffont": fixed_font,
        "monospacefont": fixed_font,
        "uitheme_v2": args.theme,
        "uithemeisbuiltin_v2": "true",
        "systemvisualstyle": str(args.theme == "light").lower(),
        "Detailed.ShowConEmuTab": "false",
        "Appearance.RevisionGraph.MergeGraphLanesHavingCommonParent": args.merge_lanes,
        "revisiongraphdrawnonrelativesgray": "true",
        "revisiongraphdrawnonrelativestextgray": args.gray_text,
    })
    if args.patch_output is not None:
        settings["lastformatpatchdir"] = str(args.patch_output)

    dictionary = ET.Element("dictionary")
    for key, value in settings.items():
        entry = ET.SubElement(dictionary, "item")
        ET.SubElement(ET.SubElement(entry, "key"), "string").text = key
        ET.SubElement(ET.SubElement(entry, "value"), "string").text = value
    ET.indent(dictionary)
    with args.destination.open("xb") as output:
        ET.ElementTree(dictionary).write(output, encoding="utf-8", xml_declaration=True)


if __name__ == "__main__":
    main()
