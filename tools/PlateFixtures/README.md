# PlateFixtures

Synthetic licence plates for tests and the tier-2 bench (block 1f). **No real plate is ever in git**: every plate here is
a made-up format (`LDL DLDL`, `DDLLL DD`, `LLD DDDL`; L a letter, D a digit) in a stroke font defined in code
(`StrokeFont`), so no font file or font licence is involved and every platform draws the same pixels. Same seed, same
bytes (`Same_seed_renders_the_same_plates`).

| Command | Output |
| --- | --- |
| `platefixtures plates --seed 1 --count 500 --out <dir> [--width 640 --height 480 --min-height 10 --max-height 60]` | Vehicle pictures (the kind of cut-out tier 2 reads) as PNG, plate heights spread evenly over the range, and `labels.csv` (`index,text,spaced,x0,y0,x1,y1,plate_height`) |
| `platefixtures clip --seed 1 --width 2560 --height 1440 --frames 250 [--labels <file>]` | Raw `rgb24` frames on stdout (a vehicle driving towards the camera, with sensor-like noise so an encoder spends a camera's bitrate), and the plate's bounds per frame |

A clip becomes H.264 or H.265 with any encoder that reads raw video, for example
`... | ffmpeg -f rawvideo -pix_fmt rgb24 -s 2560x1440 -r 25 -i - -c:v libx264 -bf 0 -g 25 -b:v 6M clip.mp4`
(BtbN's LGPL FFmpeg in the product image has no x264 or x265; use an encoder on the build machine).

The pictures are deliberately simple (flat shapes, one font). OCR accuracy on them is biased against models trained on
real plates; they rank detector recall by plate height and serve as a regression fixture, not as the accuracy figure.
