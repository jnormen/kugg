"""Verify both sides of the CLI-owned container's HTTP authentication boundary."""
import hashlib
import hmac
import os
from pathlib import Path
import sys
import time
from urllib.error import HTTPError
from urllib.request import build_opener, ProxyHandler, Request
import uuid

port = int(sys.argv[1])
key = os.environ.get("KUGG_LOCAL_KEY") or (
    Path(os.environ["KUGG_FACTORY_HOME"]) / f"serve-{port}.key"
).read_text().strip()
url = f"http://127.0.0.1:{port}/api/instance"
client = build_opener(ProxyHandler({}))
try:
    client.open(url, timeout=5)
except HTTPError as error:
    if error.code != 401:
        raise
else:
    raise SystemExit("Local instance exposed without owner credentials")
nonce = f"{int(time.time())}.{uuid.uuid4().hex}"
message = f"GET /api/instance\n{nonce}".encode()
mac = hmac.new(bytes.fromhex(key), message, hashlib.sha256).hexdigest()
request = Request(url, headers={"X-Kugg-Local": f"{nonce}.{mac}"})
with client.open(request, timeout=5) as response:
    sys.stdout.buffer.write(response.read())
