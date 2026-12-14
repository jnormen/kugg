"""Public CLI for the dispatcher, with a deterministic clock in seconds."""
import json
import subprocess
import sys


def health():
    return "ready"


def restore(snapshot, now, paused):
    for item in snapshot:
        if not paused and item["expires"] <= now:
            item["status"] = "done"
    return snapshot


def probe(label, count, now, paused):
    # The replacement process receives only persisted data.
    snapshot = [{"id": f"{label}-{i}", "status": "active", "expires": 60} for i in range(count)]
    restored = subprocess.check_output(
        [sys.executable, "-B", __file__, "restore", str(now), str(int(paused))],
        input=json.dumps(snapshot), text=True, timeout=5)
    items = json.loads(restored)
    assert [row["id"] for row in items] == [row["id"] for row in snapshot]
    return {"label": label, "count": count, "now": now, "paused": paused,
            "health": health(), "done": sum(row["status"] == "done" for row in items)}


if __name__ == "__main__":
    if sys.argv[1] == "restore":
        print(json.dumps(restore(json.load(sys.stdin), int(sys.argv[2]), bool(int(sys.argv[3])))))
    elif sys.argv[1] == "probe":
        label, count, now = sys.argv[2:5]
        assert label.isalnum() and 1 <= int(count) <= 20 and int(now) >= 0
        print(json.dumps(probe(label, int(count), int(now), "--pause" in sys.argv[5:])))
    else:
        raise SystemExit("Expected probe LABEL COUNT NOW [--pause]")
