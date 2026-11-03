"""
Plays a spoken test phrase on a Dahua camera's speaker in several ways, one after another, so a person
standing by the camera can say which ones sound clear.

Each test speaks its own number ("Test three. One, two, three, four, five. ..."), so a test that plays
cleanly names itself. The console also prints which test is playing.

Usage (from a PC on the camera's network, Windows, Python 3):
    python dahua_talk_probe.py 192.168.1.50
    python dahua_talk_probe.py 192.168.1.50 --user admin --only 1 5 7
    python dahua_talk_probe.py 192.168.1.50 --backchannel --delay 30   (the ONVIF RTSP backchannel: tests 9 to 11)

The password is asked for on the console and never stored or printed.
"""

import argparse
import getpass
import hashlib
import math
import os
import socket
import struct
import subprocess
import sys
import tempfile
import time
import wave

PATH = "/cgi-bin/audio.cgi?action=postAudio&httptype=singlepart&channel=1"
DECLARED = 9_999_999  # what Bullseye now declares, never reached


# ---------- audio ----------

def speak(text, rate, path):
    """Windows' built-in voice saying `text`, as 16-bit mono PCM at `rate` Hz, into a WAV file."""
    ps = (
        "Add-Type -AssemblyName System.Speech;"
        "$s = New-Object System.Speech.Synthesis.SpeechSynthesizer;"
        f"$f = New-Object System.Speech.AudioFormat.SpeechAudioFormatInfo({rate}, "
        "[System.Speech.AudioFormat.AudioBitsPerSample]::Sixteen, [System.Speech.AudioFormat.AudioChannel]::Mono);"
        f"$s.SetOutputToWaveFile('{path}', $f); $s.Rate = -1; $s.Speak('{text}'); $s.Dispose()"
    )
    subprocess.run(["powershell", "-NoProfile", "-Command", ps], check=True)


def read_pcm(path):
    with wave.open(path, "rb") as w:
        data = w.readframes(w.getnframes())
    return list(struct.unpack("<%dh" % (len(data) // 2), data))


def alaw(sample):
    value = sample >> 3
    if value >= 0:
        mask = 0xD5
    else:
        mask = 0x55
        value = -value - 1
    if value <= 0x1F:
        segment = 0
    else:
        segment = value.bit_length() - 5
    if segment >= 8:
        return 0x7F ^ mask
    code = (segment << 4) | ((value >> (1 if segment < 2 else segment)) & 0x0F)
    return code ^ mask


def ulaw(sample):
    value = sample >> 2
    if value < 0:
        value = -value
        mask = 0x7F
    else:
        mask = 0xFF
    value = min(value, 8159) + 33
    segment = value.bit_length() - 6
    if segment >= 8:
        return 0x7F ^ mask
    code = (segment << 4) | ((value >> (segment + 1)) & 0x0F)
    return code ^ mask


def tone(rate, seconds=1.0, hz=1000, amplitude=8000):
    return [int(amplitude * math.sin(2 * math.pi * hz * i / rate)) for i in range(int(rate * seconds))]


# ---------- HTTP with digest ----------

def recv_head(sock):
    data = b""
    while b"\r\n\r\n" not in data:
        chunk = sock.recv(4096)
        if not chunk:
            break
        data += chunk
    return data.split(b"\r\n\r\n", 1)[0].decode("latin-1")


def challenge(host, port):
    """A POST with no body, for the camera's digest challenge."""
    with socket.create_connection((host, port), timeout=5) as s:
        s.sendall(f"POST {PATH} HTTP/1.1\r\nHost: {host}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n".encode())
        head = recv_head(s)
    status = head.split("\r\n", 1)[0]
    for line in head.split("\r\n"):
        if line.lower().startswith("www-authenticate:"):
            value = line.split(":", 1)[1].strip()
            if not value.lower().startswith("digest"):
                return status, None
            fields = {}
            for part in value[6:].split(","):
                if "=" in part:
                    k, v = part.strip().split("=", 1)
                    fields[k.strip()] = v.strip().strip('"')
            return status, fields
    return status, None


def authorization(user, password, fields, nc=1):
    realm, nonce = fields["realm"], fields["nonce"]
    md5 = lambda t: hashlib.md5(t.encode()).hexdigest()
    ha1 = md5(f"{user}:{realm}:{password}")
    ha2 = md5(f"POST:{PATH}")
    cnonce = os.urandom(8).hex()
    ncs = f"{nc:08x}"
    if "auth" in fields.get("qop", ""):
        response = md5(f"{ha1}:{nonce}:{ncs}:{cnonce}:auth:{ha2}")
        header = (f'Digest username="{user}", realm="{realm}", nonce="{nonce}", uri="{PATH}", '
                  f'response="{response}", qop=auth, nc={ncs}, cnonce="{cnonce}"')
    else:
        response = md5(f"{ha1}:{nonce}:{ha2}")
        header = f'Digest username="{user}", realm="{realm}", nonce="{nonce}", uri="{PATH}", response="{response}"'
    if "opaque" in fields:
        header += f', opaque="{fields["opaque"]}"'
    return header


def post(host, port, user, password, content_type, body, bytes_per_second, framing, frame_ms=20):
    """
    Posts `body` to the talk address.
    framing: "declared" (Content-Length 9999999, raw, then close), "exact" (Content-Length = body),
             "chunked" (each frame as an HTTP chunk).
    bytes_per_second: pace the body at this rate; 0 sends it as fast as the network takes it.
    """
    status, fields = challenge(host, port)
    if fields is None:
        print(f"    the camera did not ask for a digest login ({status}); sending without one")
    headers = [f"POST {PATH} HTTP/1.1", f"Host: {host}", f"Content-Type: {content_type}", "Connection: close"]
    if fields is not None:
        headers.append("Authorization: " + authorization(user, password, fields))
    if framing == "chunked":
        headers.append("Transfer-Encoding: chunked")
    else:
        headers.append(f"Content-Length: {DECLARED if framing == 'declared' else len(body)}")

    frame = max(1, bytes_per_second * frame_ms // 1000) if bytes_per_second else 4096
    with socket.create_connection((host, port), timeout=10) as s:
        s.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)
        s.sendall(("\r\n".join(headers) + "\r\n\r\n").encode())
        start = time.perf_counter()
        sent = 0
        for i in range(0, len(body), frame):
            piece = body[i:i + frame]
            if framing == "chunked":
                s.sendall(b"%x\r\n" % len(piece) + piece + b"\r\n")
            else:
                s.sendall(piece)
            sent += len(piece)
            if bytes_per_second:
                wait = start + sent / bytes_per_second - time.perf_counter()
                if wait > 0:
                    time.sleep(wait)
        if framing == "chunked":
            s.sendall(b"0\r\n\r\n")
        # Let the camera play what it holds before the connection goes.
        time.sleep(0.5)
        s.settimeout(1.0)
        try:
            answer = recv_head(s).split("\r\n", 1)[0]
        except OSError:
            answer = "(no answer)"
    return answer or "(no answer)"


def wait_for_camera(host, port, limit=240):
    """Seconds until the camera takes a connection again (0 when it does at once), or None after `limit`."""
    start = time.perf_counter()
    while time.perf_counter() - start < limit:
        try:
            with socket.create_connection((host, port), timeout=3):
                return round(time.perf_counter() - start)
        except OSError:
            time.sleep(2)
    return None


# ---------- the tests ----------

TESTS = [
    # number, what, codec, rate, content type, framing, pace
    (1, "A-law 8 kHz, declared length, real-time (Bullseye now)", "alaw", 8000, "Audio/G.711A", "declared", True),
    (2, "A-law 8 kHz, chunked, real-time (Bullseye before)", "alaw", 8000, "Audio/G.711A", "chunked", True),
    (3, "A-law 8 kHz, exact length, real-time", "alaw", 8000, "Audio/G.711A", "exact", True),
    (4, "A-law 8 kHz, exact length, all at once (like a curl upload)", "alaw", 8000, "Audio/G.711A", "exact", False),
    (5, "mu-law 8 kHz, declared length, real-time", "ulaw", 8000, "Audio/G.711Mu", "declared", True),
    (6, "A-law 16 kHz, declared length, real-time", "alaw", 16000, "Audio/G.711A", "declared", True),
    (7, "PCM 16-bit 8 kHz, declared length, real-time", "pcm", 8000, "Audio/PCM", "declared", True),
    (8, "PCM 16-bit 16 kHz, declared length, real-time", "pcm", 16000, "Audio/PCM", "declared", True),
]

WORDS = {1: "one", 2: "two", 3: "three", 4: "four", 5: "five", 6: "six", 7: "seven", 8: "eight", 9: "nine", 10: "ten", 11: "eleven"}


def encode(codec, samples):
    if codec == "alaw":
        return bytes(alaw(s) for s in samples), 1
    if codec == "ulaw":
        return bytes(ulaw(s) for s in samples), 1
    return struct.pack("<%dh" % len(samples), *samples), 2


# ---------- the ONVIF backchannel (RTSP) ----------

REQUIRE = "www.onvif.org/ver20/backchannel"
RTSP_PATHS = [
    "/cam/realmonitor?channel=1&subtype=0&unicast=true&proto=Onvif",
    "/cam/realmonitor?channel=1&subtype=0",
]
CODECS = {"PCMA": "alaw", "PCMU": "ulaw"}


def digest_fields(value):
    fields = {}
    for part in value[6:].split(","):
        if "=" in part:
            k, v = part.strip().split("=", 1)
            fields[k.strip()] = v.strip().strip('"')
    return fields


class Rtsp:
    """One RTSP connection with digest (or basic) login, enough for DESCRIBE, SETUP, PLAY and TEARDOWN."""

    def __init__(self, host, port, user, password):
        self.sock = socket.create_connection((host, port), timeout=10)
        self.sock.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)
        self.user, self.password = user, password
        self.cseq, self.nc, self.auth, self.buffer = 0, 0, None, b""

    def _read(self):
        while True:
            # Interleaved data before an answer ($, channel, two length bytes, payload) is skipped.
            while self.buffer.startswith(b"$") and len(self.buffer) >= 4:
                size = int.from_bytes(self.buffer[2:4], "big")
                if len(self.buffer) < 4 + size:
                    break
                self.buffer = self.buffer[4 + size:]
            if not self.buffer.startswith(b"$") and b"\r\n\r\n" in self.buffer:
                break
            chunk = self.sock.recv(65536)
            if not chunk:
                raise OSError("the camera closed the connection")
            self.buffer += chunk
        head, self.buffer = self.buffer.split(b"\r\n\r\n", 1)
        head = head.decode("latin-1")
        headers = {}
        for line in head.split("\r\n")[1:]:
            if ":" in line:
                k, v = line.split(":", 1)
                headers.setdefault(k.strip().lower(), v.strip())
        length = int(headers.get("content-length", "0"))
        while len(self.buffer) < length:
            self.buffer += self.sock.recv(65536)
        body, self.buffer = self.buffer[:length], self.buffer[length:]
        return head.split("\r\n", 1)[0], headers, body.decode("latin-1")

    def _authorization(self, method, uri):
        if self.auth is None:
            return None
        kind, fields = self.auth
        if kind == "basic":
            import base64
            return "Basic " + base64.b64encode(f"{self.user}:{self.password}".encode()).decode()

        def md5(text):
            return hashlib.md5(text.encode()).hexdigest()

        realm, nonce = fields["realm"], fields["nonce"]
        ha1 = md5(f"{self.user}:{realm}:{self.password}")
        ha2 = md5(f"{method}:{uri}")
        header = f'Digest username="{self.user}", realm="{realm}", nonce="{nonce}", uri="{uri}"'
        if "auth" in fields.get("qop", ""):
            cnonce = os.urandom(8).hex()
            self.nc += 1
            nc = f"{self.nc:08x}"
            response = md5(f"{ha1}:{nonce}:{nc}:{cnonce}:auth:{ha2}")
            header += f', response="{response}", qop=auth, nc={nc}, cnonce="{cnonce}"'
        else:
            header += f', response="{md5(f"{ha1}:{nonce}:{ha2}")}"'
        if "opaque" in fields:
            header += f', opaque="{fields["opaque"]}"'
        return header

    def request(self, method, uri, extra=()):
        for attempt in range(2):
            self.cseq += 1
            lines = [f"{method} {uri} RTSP/1.0", f"CSeq: {self.cseq}", "User-Agent: talk-probe", f"Require: {REQUIRE}", *extra]
            auth = self._authorization(method, uri)
            if auth:
                lines.append("Authorization: " + auth)
            self.sock.sendall(("\r\n".join(lines) + "\r\n\r\n").encode())
            status, headers, body = self._read()
            if " 401" in status and attempt == 0:
                value = headers.get("www-authenticate", "")
                self.auth = ("digest", digest_fields(value)) if value.lower().startswith("digest") else ("basic", None)
                continue
            return status, headers, body
        return status, headers, body

    def send_rtp(self, channel, packet):
        self.sock.sendall(b"$" + bytes([channel]) + len(packet).to_bytes(2, "big") + packet)

    def close(self):
        try:
            self.sock.close()
        except OSError:
            pass


def audio_tracks(sdp):
    """Each audio section: its payload types with their rtpmap, whether the camera marks it sendonly (the backchannel), its control."""
    tracks, current = [], None
    for line in sdp.splitlines():
        if line.startswith("m="):
            current = {"m": line, "types": line.split()[3:], "maps": {}, "sendonly": False, "control": None}
            if line.startswith("m=audio"):
                tracks.append(current)
        elif current is not None:
            if line.strip() == "a=sendonly":
                current["sendonly"] = True
            elif line.startswith("a=rtpmap:"):
                pt, name = line[9:].split(" ", 1)
                current["maps"][pt] = name.strip()
            elif line.startswith("a=control:"):
                current["control"] = line[10:].strip()
    return tracks


def payload_type(track, name):
    """The track's payload type for `name` (e.g. "PCMA/8000"), or None when the camera does not offer it."""
    for pt in track["types"]:
        mapped = track["maps"].get(pt, {"8": "PCMA/8000", "0": "PCMU/8000"}.get(pt, ""))
        if mapped.upper().split("/")[:2] == name.upper().split("/")[:2]:
            return int(pt)
    return None


BACKCHANNEL_TESTS = [
    # number, what, rtpmap name, how the samples become bytes
    (9, "PCMA 8 kHz", "PCMA/8000", lambda s: bytes(alaw(x) for x in s)),
    (10, "L16 8 kHz, big-endian (how Bullseye sends L16)", "L16/8000", lambda s: struct.pack(">%dh" % len(s), *s)),
    (11, "L16 8 kHz, little-endian (the other byte order)", "L16/8000", lambda s: struct.pack("<%dh" % len(s), *s)),
]


def play_backchannel(args, password, url, base, track, pt, body, bytes_per_sample):
    control = track["control"]
    track_url = control if control and "://" in control else base.rstrip("/") + "/" + (control or "")
    rtsp = Rtsp(args.host, args.rtsp_port, args.user, password)
    try:
        rtsp.request("DESCRIBE", url, ["Accept: application/sdp"])
        status, headers, _ = rtsp.request("SETUP", track_url, ["Transport: RTP/AVP/TCP;unicast;interleaved=0-1"])
        transport = headers.get("transport", "")
        print(f"    SETUP {status}")
        session = headers.get("session", "").split(";")[0]
        status, _, _ = rtsp.request("PLAY", url, [f"Session: {session}", "Range: npt=0.000-"])
        print(f"    PLAY {status}")
        channel = int(transport.split("interleaved=")[1].split("-")[0].split(";")[0]) if "interleaved=" in transport else 0
        per_packet = 160 * bytes_per_sample  # 20 ms at 8 kHz
        ssrc = int.from_bytes(os.urandom(4), "big")
        start = time.perf_counter()
        for n, i in enumerate(range(0, len(body), per_packet)):
            stamp = (i // bytes_per_sample) & 0xFFFFFFFF
            header = (bytes([0x80, (0x80 if n == 0 else 0) | pt]) + (n & 0xFFFF).to_bytes(2, "big")
                      + stamp.to_bytes(4, "big") + ssrc.to_bytes(4, "big"))
            rtsp.send_rtp(channel, header + body[i:i + per_packet])
            wait = start + (n + 1) * 0.02 - time.perf_counter()
            if wait > 0:
                time.sleep(wait)
        time.sleep(0.5)
        status, _, _ = rtsp.request("TEARDOWN", url, [f"Session: {session}"])
        print(f"    TEARDOWN {status}")
    except OSError as error:
        print(f"    failed: {error}")
    finally:
        rtsp.close()


def run_backchannel(args, password, folder):
    print("Backchannel: asking the camera what it offers (no sound yet).\n")
    offers = []
    for path in RTSP_PATHS:
        url = f"rtsp://{args.host}:{args.rtsp_port}{path}"
        try:
            rtsp = Rtsp(args.host, args.rtsp_port, args.user, password)
            status, headers, sdp = rtsp.request("DESCRIBE", url, ["Accept: application/sdp"])
            rtsp.close()
        except OSError as error:
            print(f"  {path}\n    failed: {error}")
            continue
        print(f"  {path}\n    {status}")
        for track in audio_tracks(sdp):
            direction = "sendonly = BACKCHANNEL" if track["sendonly"] else "the camera's own sound"
            names = ", ".join(f"{pt}:{track['maps'].get(pt, '?')}" for pt in track["types"])
            print(f"    {track['m']}   [{direction}]   codecs {names}   control={track['control']}")
            if track["sendonly"]:
                offers.append((url, headers.get("content-base", url), track))
    if not offers:
        print("\nNo backchannel was offered, so nothing was played.")
        return

    tests = [t for t in BACKCHANNEL_TESTS if not args.only or t[0] in args.only]
    if args.delay:
        print(f"\nStarting in {args.delay:g} s: go to the camera.")
        time.sleep(args.delay)
    for number, what, name, pack in tests:
        # The first address that offers this codec (proto=Onvif comes first).
        found = next(((url, base, track, payload_type(track, name)) for url, base, track in offers if payload_type(track, name) is not None), None)
        if found is None:
            print(f"\nTest {number}: {what}: the camera does not offer {name}, skipped")
            continue
        url, base, track, pt = found
        wav = os.path.join(folder, f"test{number}.wav")
        speak(f"Test {WORDS[number]}. One, two, three, four, five. The quick brown fox jumps over the lazy dog.", 8000, wav)
        samples = read_pcm(wav) + [0] * 2000 + tone(8000)
        print(f"\nTest {number}: {what}, payload type {pt}, on {url}")
        play_backchannel(args, password, url, base, track, pt, pack(samples), 1 if name.startswith("PCM") else 2)
        time.sleep(args.gap)


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("host", help="the camera's address, e.g. 192.168.1.50")
    parser.add_argument("--port", type=int, default=80)
    parser.add_argument("--user", default="admin")
    parser.add_argument("--only", type=int, nargs="*", help="run only these test numbers")
    parser.add_argument("--gap", type=float, default=3.0, help="seconds of quiet between tests")
    parser.add_argument("--backchannel", action="store_true", help="test the ONVIF RTSP backchannel instead of the HTTP audio API")
    parser.add_argument("--rtsp-port", type=int, default=554)
    parser.add_argument("--delay", type=float, default=0, help="seconds to wait before the first sound, to walk to the camera")
    args = parser.parse_args()
    password = getpass.getpass(f"Password for {args.user}@{args.host}: ")
    if args.backchannel or (args.only and any(n >= 9 for n in args.only)):
        run_backchannel(args, password, tempfile.mkdtemp(prefix="talkprobe-"))
        return 0

    tests = [t for t in TESTS if not args.only or t[0] in args.only]
    folder = tempfile.mkdtemp(prefix="talkprobe-")
    print("Stand by the camera. Each test says its own number.\n")
    if args.delay:
        print(f"Starting in {args.delay:g} s: go to the camera.")
        time.sleep(args.delay)
    for number, what, codec, rate, content_type, framing, pace in tests:
        path = os.path.join(folder, f"test{number}-{rate}.wav")
        speak(f"Test {WORDS[number]}. One, two, three, four, five. The quick brown fox jumps over the lazy dog.", rate, path)
        samples = read_pcm(path) + [0] * (rate // 4) + tone(rate)
        body, width = encode(codec, samples)
        down = wait_for_camera(args.host, args.port)
        if down is None:
            print(f"Test {number}: skipped, the camera has not answered for 4 minutes")
            continue
        if down > 0:
            print(f"    (the camera was unreachable for {down} s before this test: it probably restarted)")
        print(f"Test {number}: {what}  ({len(samples) / rate:.1f} s)")
        try:
            answer = post(args.host, args.port, args.user, password, content_type, body, rate * width if pace else 0, framing)
            print(f"    camera answered: {answer}")
        except OSError as error:
            print(f"    failed: {error}")
        time.sleep(args.gap)
        if wait_for_camera(args.host, args.port, limit=3) is None:
            print("    the camera stopped answering after this test: it is probably restarting. Waiting for it...")

    print("\nDone. Note which test numbers sounded clear, garbled, or silent.")


if __name__ == "__main__":
    sys.exit(main())
