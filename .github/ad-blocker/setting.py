"""setting.py <0|1|show>: read or write "Block ads and trackers" while Orion is closed."""
import glob, os, sqlite3, sys
KEY = "settings::privacy::block_ads_and_trackers"
path = glob.glob(os.path.join(os.environ["LOCALAPPDATA"], "com.kagi.orion", "data", "Profiles", "*", "profile.db"))[0]
db = sqlite3.connect(path)
if sys.argv[1] != "show":
    changed = db.execute("UPDATE settings SET value = ? WHERE key = ?", (sys.argv[1], KEY)).rowcount
    assert changed == 1, changed
    db.commit()
row = db.execute("SELECT value FROM settings WHERE key = ?", (KEY,)).fetchone()
print(row[0] if row else "unset")
