# G.726 tones

One second of a 1 kHz sine (lavfi's `sine`, 1/8 of full scale) at 8 kHz mono, encoded as G.726 at 16, 24, 32
and 40 kbit/s by the ffmpeg in CameraSim's image (`bluenviron/mediamtx:1.21.2-ffmpeg`, ffmpeg 8.1.2). The streams
are raw `g726le`: RFC 3551 packing, each code word starting at the least significant free bit of an octet.

Made once, from Bash in the repository root, with no network and nothing published:

```sh
for b in 16 24 32 40; do
  docker run --rm --network none --label com.docker.compose.project=bullseye-dev --entrypoint ffmpeg \
    bluenviron/mediamtx:1.21.2-ffmpeg -hide_banner -v error \
    -f lavfi -i sine=frequency=1000:sample_rate=8000:duration=1 -ac 1 -c:a g726le -b:a ${b}k -f g726le - \
    > tests/Bullseye.Tests.Unit/Audio/Fixtures/tone-1khz-$b.g726
done
```

The files are 2,000, 3,000, 4,000 and 5,000 octets: 8,000 code words each.
