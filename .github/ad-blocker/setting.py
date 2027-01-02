"""setting.py <0|1|show>: read or write "Block ads and trackers" while Orion is closed."""
import glob, os, sqlite3, sys
KEY = "settings::privacy::block_ads_and_trackers"
path = glob.glob(os.path.join(os.environ["LOCALAPPDATA"], "com.kagi.orion", "data", "Profiles", "*", "profile.db"))[0]
db = sqlite3.connect(path)
if sys.argv[1] != "show":
    for (profile,) in db.execute("SELECT id FROM profiles").fetchall():
        db.execute("INSERT INTO settings (profile_id, key, type, value) VALUES (?, ?, 'boolean', ?) "
                   "ON CONFLICT(profile_id, key) DO UPDATE SET value = excluded.value", (profile, KEY, sys.argv[1]))
    db.commit()
row = db.execute("SELECT value FROM settings WHERE key = ?", (KEY,)).fetchone()
print(row[0] if row else "unset")
