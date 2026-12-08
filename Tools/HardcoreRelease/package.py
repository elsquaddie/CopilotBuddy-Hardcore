"""Create a Windows test ZIP from dotnet publish output and existing repo data."""
import argparse
from copy import deepcopy
from pathlib import Path
import xml.etree.ElementTree as ET
from zipfile import ZIP_DEFLATED, ZipFile

ROOT = Path(__file__).resolve().parents[2]
SOURCE = "Default Profiles/Questbot leveling/Profile v3/"
STARTERS = {
    "Tauren": ("Horde/Starter Guides (1-12)_Mulgore (1-12) [Tauren Starter].xml", {747, 750, 752, 753, 755, 757, 763, 780}),
    "NightElf": ("Alliance/Starter Guides (1-11)_Night Elf Starter (1-11).xml", {456, 457, 458, 4495}),
}
MULGORE_CATALOG = {
    761: 5, 767: 5, 771: 5,
    743: 7, 745: 7, 749: 7, 766: 7,
    746: 8,
}


def starter(data: bytes, race: str, quest_ids: set[int]) -> bytes:
    original = ET.fromstring(data)
    profile = ET.Element("HBProfile")
    for tag, text in [("Name", f"Hardcore test - {race}"), ("MinLevel", "1"), ("MaxLevel", "31"), ("ContinentID", "1")]:
        ET.SubElement(profile, tag).text = text
    for quest in original.findall("Quest"):
        if int(quest.get("Id", "0")) in quest_ids:
            profile.append(deepcopy(quest))
    order = ET.SubElement(profile, "QuestOrder")
    for step in original.findall("QuestOrder/*"):
        if step.tag in {"PickUp", "TurnIn", "Objective"} and int(step.get("QuestId", "0")) in quest_ids:
            order.append(deepcopy(step))
    for quest_id in quest_ids:
        assert {"PickUp", "TurnIn"} <= {s.tag for s in order if s.get("QuestId") == str(quest_id)}, quest_id
    assert any(s.tag == "Objective" for s in order)
    ET.indent(profile, space="  ")
    return ET.tostring(profile, encoding="utf-8", xml_declaration=True)


def mulgore_catalog(data: bytes) -> bytes:
    profile = ET.fromstring(starter(data, "Mulgore village", set(MULGORE_CATALOG)))
    order = profile.find("QuestOrder")
    order.set("HardcoreCatalog", "true")
    for pickup in order.findall("PickUp"):
        pickup.set("HardcoreMinLevel", str(MULGORE_CATALOG[int(pickup.get("QuestId"))]))
    return ET.tostring(profile, encoding="utf-8", xml_declaration=True)


def package(publish: Path, output: Path) -> None:
    if not (publish / "CopilotBuddy.exe").is_file():
        raise SystemExit("Publish CopilotBuddy for win-x86 first; CopilotBuddy.exe not found.")
    output.parent.mkdir(parents=True, exist_ok=True)
    temporary = output.with_suffix(".tmp")
    with ZipFile(temporary, "w", ZIP_DEFLATED, compresslevel=5) as dst, ZipFile(ROOT / "output.zip") as stock:
        written = set()

        def add(name: str, content: bytes) -> None:
            if name not in written:
                dst.writestr(name, content)
                written.add(name)

        for file in sorted(publish.rglob("*")):
            if file.is_file() and file.suffix != ".pdb":
                add(file.relative_to(publish).as_posix(), file.read_bytes())
        for file in [ROOT / "Lib/Navigation.dll", ROOT / "Spells.bin", ROOT / "data.bin"]:
            add(file.name, file.read_bytes())
        for info in stock.infolist():
            name = info.filename.replace("\\", "/")
            if not info.is_dir() and name.startswith("Data/") and ".." not in name.split("/"):
                add(name, stock.read(info))
        for race, (source, ids) in STARTERS.items():
            add(f"Hardcore Profiles/{race}-starter.xml", starter(stock.read(SOURCE + source), race, ids))
        add("Hardcore Profiles/Mulgore-catalog.xml", mulgore_catalog(stock.read(SOURCE + STARTERS["Tauren"][0])))
        add("START-HERE.ru.md", (ROOT / "HARDCORE-WINDOWS.md").read_bytes())
    with ZipFile(temporary) as z:
        assert z.testzip() is None
    temporary.replace(output)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("publish", type=Path)
    parser.add_argument("zip", type=Path)
    args = parser.parse_args()
    package(args.publish, args.zip)
    print(args.zip)
