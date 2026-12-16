"""Offline-only F2 fixture. Never reset a played character or reuse its inventory."""
from pathlib import Path
import fcntl
import json
from math import dist
import re
import subprocess
import sys

from training import druid_talents, learning_order
from f2_travel import INDEX

BASE = Path("/opt/buddylab/baseline")
RUN = BASE / "runtime"
DATA = BASE / "assets/dbc"
NAME = "Taurleaf"
GEAR = {1: 30419, 2: 4252, 4: 14570, 5: 4249, 6: 14574, 7: 14568, 8: 897,
        9: 6397, 10: 1076, 11: 20821, 14: 4447, 15: 2013}
PACK = [(6948, 1), (7005, 1), (1205, 20), (3770, 20), (929, 5), (3385, 5),
        (3530, 20), (2318, 20), (2319, 20), (2320, 20), (2321, 20), (2592, 20), (17034, 5)]
BARS = {0: 5179, 1: 8926, 2: 1062, 3: 2912, 4: 2090, 5: 5188, 6: 8939, 7: 20549,
        8: 768, 9: 5487, 10: 783, 11: 18990, 24: 5232, 25: 1075, 26: 8946, 27: 2782,
        28: 50768, 29: 20484, 30: 3104, 31: 3102, 32: 3274, 33: 1066,
        72: 1082, 73: 1822, 74: 1079, 75: 5221, 76: 5217, 77: 5215, 78: 20549,
        80: 768, 81: 5487, 82: 783, 83: 18990,
        96: 6808, 97: 780, 98: 1735, 99: 5211, 100: 5229, 101: 6795, 102: 20549,
        104: 768, 105: 5487, 106: 783}
SKILLS = {54: 120, 95: 120, 109: 300, 115: 300, 124: 120, 134: 120, 136: 120,
          162: 120, 183: 120, 414: 1, 415: 1, 573: 120, 574: 120, 777: 1, 778: 1,
          762: 75, 165: 150, 393: 150, 129: 150, 185: 150}


def require(ok, message):
    if not ok:
        raise RuntimeError(message)


def sql(statement):
    result = subprocess.run(["mysql", "--no-defaults", "--protocol=socket",
                             f"--socket={RUN}/mysql/mysql.sock", "-uroot", "-BN", "acore_characters"],
                            input=statement, text=True, capture_output=True)
    if result.returncode:
        code = re.search(r"ERROR (\d+).*?at line (\d+)", result.stderr)
        raise RuntimeError("F2 database check failed " + (str(code.groups()) if code else ""))
    return result.stdout.strip()


def identity():
    require(sql("SELECT @@port=13316 AND @@datadir='/var/lib/mysql/' AND @@bind_address='127.0.0.1'") == "1",
            "Unexpected database")
    require(sql("SELECT CONCAT(name,'/',address,'/',port) FROM acore_auth.realmlist WHERE id=1")
            == "BuddyLab Local/127.0.0.1/8085", "Unexpected realm")
    with (RUN / "test-account-secret").open() as secret:
        username = secret.readline().strip()
    require(re.fullmatch(r"BUDDYLAB[0-9A-F]{6}", username), "Unknown fixture account")
    account = sql(f"SELECT id FROM acore_auth.account WHERE username='{username}'")
    require(account.isdigit() and int(account) > 0, "Missing fixture account")
    return int(account)


def talents():
    profiles = json.loads(Path(__file__).with_name("training").joinpath("mass.json").read_bytes())
    profile, = [p for p in profiles if p["level"] == 24 and p["build"] == "cat"]
    catalog = druid_talents(DATA / "Talent.dbc")
    return [catalog[k].spells[n-1] for k, n in learning_order(profile["points"], 24, catalog)]


def spells():
    rows = sql("""SELECT DISTINCT SpellId FROM acore_world.trainer_spell WHERE
        (TrainerId=33 AND ReqLevel<=24) OR (TrainerId IN(61,75,81) AND ReqSkillLine IN(165,185,129)
        AND ReqSkillRank<=120 AND ReqLevel<=24 AND SpellId NOT IN(2154,3412))""")
    return set(map(int, rows.split())) | {5487, 6807, 6795, 8946, 18960, 33388, 18990, 8613, 8617,
        2108, 3104, 2550, 3102, 3273, 3274, 2149, 2152, 2538, 3275, 5176, 5185}


def insert(table, fields, rows):
    return f"INSERT INTO {table} ({fields}) VALUES " + ",".join(f"(@hero,{row})" for row in rows) + ";"


def check(condition):
    return f"INSERT INTO verified VALUES (COALESCE(({condition}),0));"


def starting_mask(world, zone, position):
    """Keep the tauren defaults and credit only the closest local departure point."""
    records = json.loads(INDEX.read_text(encoding="utf-8"))
    require(records["Version"] == 1, "Invalid service catalog")
    nearby = ((dist(position, (p["X"], p["Y"], p["Z"])), p["Node"])
              for p in records["Services"]
              if p["Map"] == world and p["Zone"] == zone and p["Node"])
    distance, node = min(nearby, default=(float("inf"), None))
    nodes = {22, 99}
    if distance <= 60:
        nodes.add(node)
    words = [0] * 14
    for value in nodes:
        require(1 <= value <= len(words) * 32, "Taxi node outside mask")
        index, bit = divmod(value - 1, 32)
        words[index] |= 1 << bit
    return " ".join(map(str, words)) + " "


def bootstrap(account):
    items = {slot: (entry, 1) for slot, entry in GEAR.items()}
    items.update({slot: (1725, 1) for slot in range(19, 23)})
    items.update(enumerate(PACK, 23))
    cache = "".join(f"{items.get(i, (0, 0))[0]} 0 " for i in range(23))
    known, build = spells(), talents()
    location = "FROM acore_world.game_tele WHERE id=190 AND map=1 AND name='CampTaurajo'"
    coords = sql("SELECT position_x,position_y,position_z " + location)
    origin = tuple(map(float, coords.split()))
    mask = starting_mask(1, 17, origin)
    require(set(BARS.values()) <= known | {20549}, "Invalid hotbar")
    return [
        "CREATE TEMPORARY TABLE verified (ok int NOT NULL CHECK (ok=1));",
        "START TRANSACTION;",
        check(f"(SELECT online FROM acore_auth.account WHERE id={account})=0"),
        check(f"(SELECT COUNT(*) FROM characters WHERE account={account} AND deleteDate IS NULL)<10"),
        check(f"NOT EXISTS(SELECT 1 FROM characters WHERE name='{NAME}')"),
        "SET @hero=(SELECT COALESCE(MAX(guid),0)+1 FROM characters);",
        "SET @item=(SELECT COALESCE(MAX(guid),0) FROM item_instance);",
        "SELECT position_x,position_y,position_z,orientation INTO @x,@y,@z,@o " + location + ";",
        check("ABS(@x+2363.11)<2 AND ABS(@y+1913.78)<2 AND ABS(@z-95.78)<2"),
        f"""INSERT INTO characters (guid,account,name,race,class,gender,level,money,position_x,
        position_y,position_z,map,orientation,taximask,cinematic,zone,health,power1,power4,
        watchedFaction,equipmentCache,innTriggerId,actionBars,logout_time)
        VALUES (@hero,{account},'{NAME}',6,11,0,24,100000,@x,@y,@z,1,@o,
        '{mask}',1,17,65535,65535,100,4294967295,'{cache}',0,1,UNIX_TIMESTAMP());""",
        "INSERT INTO character_homebind VALUES (@hero,1,17,@x,@y,@z);",
        insert("character_skills", "guid,skill,value,max", (f"{k},{min(v,120) if v==150 else v},{v}"
                                                          for k, v in SKILLS.items())),
        insert("character_talent", "guid,spell,specMask", (f"{spell},1" for spell in build)),
        insert("character_spell", "guid,spell,specMask", (f"{spell},255" for spell in sorted(known))),
        insert("character_action", "guid,spec,button,action,type", (f"0,{k},{v},0" for k,v in BARS.items())),
        "CREATE TEMPORARY TABLE supplies (slot int PRIMARY KEY, entry int, amount int) ENGINE=InnoDB;",
        "INSERT INTO supplies VALUES " + ",".join(f"({k},{v},{n})" for k,(v,n) in items.items()) + ";",
        """INSERT INTO item_instance(guid,itemEntry,owner_guid,count,charges,flags,enchantments,durability)
        SELECT @item+s.slot+1,t.entry,@hero,s.amount,CONCAT_WS(' ',t.spellcharges_1,t.spellcharges_2,
          t.spellcharges_3,t.spellcharges_4,t.spellcharges_5,''),IF(s.slot<19 OR t.entry=6948,1,0),
          REPEAT('0 ',36),t.MaxDurability FROM supplies s JOIN acore_world.item_template t ON t.entry=s.entry
        WHERE t.RequiredLevel<=24 AND t.stackable>=s.amount AND (s.slot>=19 OR (t.AllowableClass&1024 AND t.AllowableRace&32));""",
        check(f"ROW_COUNT()={len(items)}"),
        "INSERT INTO character_inventory (guid,bag,slot,item) SELECT @hero,0,slot,@item+slot+1 FROM supplies;",
        f"""UPDATE acore_auth.realmcharacters SET numchars=(SELECT COUNT(*) FROM characters
        WHERE account={account} AND deleteDate IS NULL) WHERE realmid=1 AND acctid={account};""",
        check(f"(SELECT numchars FROM acore_auth.realmcharacters WHERE realmid=1 AND acctid={account})="
              f"(SELECT COUNT(*) FROM characters WHERE account={account} AND deleteDate IS NULL)"),
        check(f"(SELECT count(*) FROM character_spell WHERE guid=@hero)={len(known)}"),
        check(f"(SELECT count(*) FROM character_talent WHERE guid=@hero)={len(build)}"),
    ]


def run(mode):
    require(mode in ("check", "create", "dry-run"), "Expected check, dry-run or create")
    account = identity()
    where = f"account={account} AND name='{NAME}' AND race=6 AND class=11 AND deleteDate IS NULL"
    if mode != "check":
        require(not subprocess.check_output(["ss", "-H", "-ltn", "( sport = :8085 or sport = :3724 )"]),
                "Stop the local world before provisioning")
        require(not sql("SELECT guid FROM characters WHERE online<>0"), "Characters online")
        if not sql(f"SELECT guid FROM characters WHERE {where}"):
            sql("\n".join(bootstrap(account) + ["COMMIT;" if mode == "create" else "ROLLBACK;"]))
            if mode == "dry-run":
                require(not sql(f"SELECT guid FROM characters WHERE {where}"), "Rollback failed")
                print("Transaction validated and rolled back")
                return
    hero = sql(f"SELECT guid FROM characters WHERE {where}")
    require(hero.isdigit(), "F2 druid is missing")
    result = sql(f"""SELECT level,zone,online,(SELECT count(*) FROM character_talent WHERE guid={hero}),
        (SELECT count(*) FROM character_spell WHERE guid={hero}),
        (SELECT count(*) FROM character_inventory i JOIN item_instance t ON i.item=t.guid
            WHERE i.guid={hero} AND t.owner_guid={hero}),
        (SELECT count(*) FROM character_skills WHERE guid={hero} AND skill IN (165,393,185,129) AND value>=120)
        FROM characters WHERE guid={hero}""")
    print("F2 level zone online talents spells inventory professions:", result)


if __name__ == "__main__":
    with (RUN / "lifecycle.lock").open("a") as lock:
        fcntl.flock(lock, fcntl.LOCK_EX)
        run(sys.argv[1])
