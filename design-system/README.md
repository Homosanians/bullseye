# Bullseye design system

This is the visual specification for the Bullseye web UI. It was measured from eleven reference screenshots of an existing NVR web UI that the owner supplied ("shot 1" to "shot 11" below). The screenshots are not in the repository.

Files:

| File | Content |
|---|---|
| `tokens.css` | Every foundation value as a CSS custom property on `:root` |
| `components.css` | Component styles, built only from the tokens |
| `specimen.html` | Seven reference views (a to g), a block of further components (h) and the settings area (i), plain HTML; a button at the top right switches light and dark |
| `verification/render-*.png` | The specimen rendered in headless Chrome at reference scale |
| `verification/numbers.md` | The numeric comparison of the render against the references |
| `verification/font-candidates.png`, `icon-stroke-candidates.png` | Renders of the open font and icon candidates |

## What is and is not reproduced

- **Typeface.** The reference product's font cannot be extracted from screenshots and was not obtained elsewhere. The specification uses **Lato** (SIL Open Font License). Lato is the closest open equivalent, not the original.
- **Icons.** The reference product's icons were not extracted or obtained. The specification uses **Lucide** (ISC License) at stroke width 1.25. Lucide is the closest open equivalent in stroke weight and size, not the original; individual glyph shapes differ.
- **Not reproduced at all:** the product name, the logo and wordmark, and all product photographs and camera images. The specimen uses grey placeholder boxes, its own sample text and no logo.

## Scale of the references

The screenshots are video frames about 1350 px wide. The UI in them is scaled by **0.941** (raw px per CSS px). Shots 1, 2, 3, 4, 6, 8 and 11 give this factor independently. Shot 5 may be about 1 % smaller (see Residual differences); shots 7, 9 and 10 have no long repeated feature and were assumed to be the same.

The factor comes from repeated features, where the error of one edge is divided by the number of repeats:

| Feature | Shot | Raw px | If the CSS value is | Scale |
|---|---|---|---|---|
| Table row pitch, 20 rows | 2 | 30.107 | 32 | 0.9408 |
| Table row pitch, 14 rows | 3 | 30.115 | 32 | 0.9411 |
| Table row pitch, 10 rows | 6 | 30.1 | 32 | 0.941 |
| Checkbox list pitch, 20 rows | 4, 11 | 22.58 | 24 | 0.9408 |
| Checkbox list pitch, 4 rows | 1 | 26.31 | 28 | 0.9396 |
| Checkbox box (border centre to border centre + 1 border) | 1, 4 | 15.05 | 16 | 0.9406 |

Other candidate factors were rejected: at 1.0 the row would be 30.1 px and the checkbox 15 px; at 0.75 (a 1920 px capture) the row would be 40 px but the checkbox 20 px, the controls 40 px and the top bar 62.7 px. Only 0.941 sends rows, controls and checkboxes to 32, 32 and 16 together. A 1440 px wide viewport scaled to 1355 px gives 0.941; the frames are each cropped by a few pixels (widths 1345 to 1362), so absolute positions were always measured relative to an edge inside the frame.

All tables give the raw measurement beside the CSS value. CSS value = raw / 0.941.

## How the scale was inferred

Raw measurements are not design values. A measured 8.5 px gap is noise around 8. The method:

1. **Collect.** 51 gaps and paddings, 58 sizes and pitches and 16 corner radii were measured across the screenshots with one script (colour runs along a scan line, sub-pixel line centroids, bounding boxes of ink, a circle fit for corners). Each was converted to CSS px.
2. **Histogram.** The distributions are below. Spacing clusters at 8 to 9 and at 16 to 17, with small clusters at 5 to 6, 12 to 13 and 20 to 21. Sizes cluster overwhelmingly at 32.
3. **Fit candidate grids.** For each candidate the residual of every measurement to its nearest grid value was computed, over all measurements together. A finer grid always has a smaller residual, so the residual is compared with the residual that unrelated values would have on that grid (a quarter of the step).
4. **Snap.** Each measurement is snapped to the chosen scale. Residuals above 1 CSS px are flagged as outliers and explained.

Reading of the fit: on a 1 px or 2 px grid the data is no better than chance (0.25 against 0.25, 0.46 against 0.50), so the 1 px structure is noise. On the 4 px grid the mean residual is 0.63 px against 1.00 px expected, and on the 8 px grid 1.20 px against 2.00 px. The values therefore sit on a **4 px base**, with 8 and 16 as the dominant steps. The named scale 2, 4, 6, 8, 12, 16, 20, 24 has a mean residual of 0.53 px. The measurement noise is about 0.5 raw px per edge, and most gaps measure about 0.5 px too large because they are counted between blurred edges.

The value 6 has the weakest evidence: six measurements fall at 5 to 6 px. Four of them are explained by a 4 px gap plus the empty margin inside an icon box or a glyph. Two (label to input in the modal) are not, so 6 px is kept as `--space-1-5`.

The top bar and the rail are 50 px, not 48. Six measurements in three screenshots give 47 or 48 raw px (49.9 to 51.0 CSS px); 48 CSS px would be 45.2 raw px. The evidence for the off-grid 50 is strong, so it is a token.

Radii: all sixteen fits fall between 2.9 and 5.0 CSS px, with no second cluster, and 4 px has the smallest residual of the candidates 2, 3, 4, 6 and 8. One radius, 4 px, is used everywhere. The three 2.9 px values are the primary button (two corners) and the checked checkbox in shot 1; the same button measures 4.3 px in shot 8. The title input of shot 1 (`#f6f6f6` on white) was measured too, but the contrast is too low for the corner fit to converge, so it is not in the table.

### Spacing: candidate grids (n = 51)

| Candidate | Mean abs. residual (CSS px) | RMS | Max | Mean residual expected for unrelated values | Measurements off by more than 1 px |
|---|---|---|---|---|---|
| 1 px grid | 0.25 | 0.31 | 0.50 | 0.25 | 0 of 51 |
| 2 px grid | 0.46 | 0.56 | 1.00 | 0.50 | 0 of 51 |
| 4 px grid | 0.63 | 0.81 | 1.87 | 1.00 | 12 of 51 |
| 8 px grid | 1.20 | 1.71 | 3.96 | 2.00 | 20 of 51 |
| named scale 2, 4, 6, 8, 12, 16, 20, 24 | 0.53 | 0.66 | 1.53 | n/a | 7 of 51 |

### Sizes: candidate grids (n = 58)

| Candidate | Mean abs. residual (CSS px) | RMS | Max | Expected for unrelated values | Off by more than 1 px |
|---|---|---|---|---|---|
| 1 px grid | 0.19 | 0.24 | 0.47 | 0.25 | 0 of 58 |
| 2 px grid | 0.31 | 0.42 | 1.00 | 0.50 | 0 of 58 |
| 4 px grid | 0.52 | 0.78 | 1.95 | 1.00 | 9 of 58 |
| 8 px grid | 1.27 | 1.90 | 3.96 | 2.00 | 22 of 58 |
| named sizes 4, 6, 8, 16, 20, 24, 28, 32, 40, 44, 50, 64 | 0.32 | 0.46 | 1.43 | n/a | 3 of 58 |

### Spacing histogram (CSS px, 1 px bins)

```
   2 | # 1
   5 | #### 4
   6 | ## 2
   7 | ## 2
   8 | #### 4
   9 | ############# 13
  12 | ## 2
  13 | ### 3
  15 | ## 2
  16 | ########## 10
  17 | ### 3
  18 | # 1
  19 | # 1
  21 | ## 2
  25 | # 1
```

### Size histogram (CSS px, 1 px bins)

```
   4 | # 1
   6 | # 1
   7 | ## 2
  15 | ## 2
  16 | #### 4
  17 | ## 2
  20 | ## 2
  21 | # 1
  23 | # 1
  24 | #### 4
  27 | # 1
  28 | #### 4
  31 | ## 2
  32 | ################## 18
  39 | # 1
  40 | # 1
  44 | ## 2
  45 | ## 2
  50 | ##### 5
  51 | # 1
  64 | # 1
```

### Radius histogram (CSS px, 0.5 px bins)

```
   3 | #### 4
 3.5 | ## 2
   4 | ### 3
 4.5 | #### 4
   5 | ### 3
```

### Radius: candidate single values (n = 16)

| Candidate radius | Mean abs. residual (CSS px) |
|---|---|
| 2 | 1.95 |
| 3 | 0.98 |
| 4 | 0.57 |
| 6 | 2.05 |
| 8 | 4.05 |

### Spacing: raw measurement, inferred value, residual

| Measurement | Shot | Raw px | CSS px (raw / 0.941) | Inferred | Residual | Region |
|---|---|---|---|---|---|---|
| rail edge to page content | 1 | 15 | 15.9 | 16 | -0.1 | x 47..61 |
| rail edge to table | 2 | 14.5 | 15.4 | 16 | -0.6 | x 44..58 |
| rail edge to filter sidebar | 5 | 14.5 | 15.4 | 16 | -0.6 | x 53..67 |
| rail edge to settings nav item | 8 | 8 | 8.5 | 8 | +0.5 | x 44..52 |
| top bar to search field | 2 | 15 | 15.9 | 16 | -0.1 | y 47..62 |
| top bar to first nav item | 8 | 15 | 15.9 | 16 | -0.1 | y 47..62 |
| search field to table header box | 2 | 14.7 | 15.6 | 16 | -0.4 | y 91.5..106.2 (header box derived from row pitch) |
| title input to Create button | 1 | 7.5 | 8.0 | 8 | -0.0 | x 406.5..414 |
| title input to cards | 1 | 8 | 8.5 | 8 | +0.5 | y 126.5..134.5 |
| card to card gutter | 1 | 8 | 8.5 | 8 | +0.5 | x 482..490 |
| card edge to tile | 1 | 15 | 15.9 | 16 | -0.1 | x 62..77 |
| tile to tile | 1 | 7.5 | 8.0 | 8 | -0.0 | x 135.5..143 |
| tiles to first checkbox | 1 | 15.4 | 16.4 | 16 | +0.4 | y 243..258.4 |
| checkbox to checkbox (pitch minus box) | 1 | 11.25 | 12.0 | 12 | -0.0 | pitch 26.31, box 15.06 |
| checkbox to label | 1 | 8 | 8.5 | 8 | +0.5 | x 92..100 |
| label to Labs badge | 1 | 5.5 | 5.8 | 6 | -0.2 | x 192.5..198 |
| last checkbox to text input | 1 | 7.5 | 8.0 | 8 | -0.0 | y 378.5..386 |
| input edge to text | 1 | 8 | 8.5 | 8 | +0.5 | x 77..85 |
| card edge to inner panel | 1 | 15 | 15.9 | 16 | -0.1 | x 490..505 |
| panel edge to search | 1 | 8 | 8.5 | 8 | +0.5 | x 505..513 |
| search to select | 1 | 7 | 7.4 | 8 | -0.6 | x 746..753 |
| search to first list checkbox | 1 | 12.5 | 13.3 | 12 | +1.3 **outlier** | y 258.5..271 |
| last list checkbox to panel edge | 1 | 12.7 | 13.5 | 12 | +1.5 **outlier** | y 391.3..404 |
| panel to card bottom | 1 | 15 | 15.9 | 16 | -0.1 | y 404..419 |
| Select All to card edge | 1 | 16 | 17.0 | 16 | +1.0 **outlier** | x 893..909 |
| chip inset in field | 1 | 4.5 | 4.8 | 4 | +0.8 | x 932.5..937 |
| avatar to chip name | 1 | 4.5 | 4.8 | 4 | +0.8 | x 958.5..963 |
| search field to segmented control | 3 | 8 | 8.5 | 8 | +0.5 | x 289..297 |
| segment text to divider | 3 | 8 | 8.5 | 8 | +0.5 | x 381..389 |
| toolbar icon to label | 3 | 5.5 | 5.8 | 6 | -0.2 | x 873.5..879 |
| modal edge to field (side padding) | 6 | 19.5 | 20.7 | 20 | +0.7 | x 517..536.5 |
| modal buttons to bottom edge | 6 | 18 | 19.1 | 20 | -0.9 | y 581.5..599.5 |
| modal last input to buttons | 6 | 19.5 | 20.7 | 20 | +0.7 | y 532.5..552 |
| modal Cancel to Proceed | 6 | 8.5 | 9.0 | 8 | +1.0 **outlier** | x 672.5..681 |
| modal input to next label box | 6 | 8.7 | 9.2 | 8 | +1.2 **outlier** | y 474.5..483.2 |
| modal label box to input | 6 | 4.8 | 5.1 | 6 | -0.9 | y 440.2..445 |
| form row gap (pitch minus control) | 8 | 15 | 15.9 | 16 | -0.1 | pitch 45 at y 77, 122, 167, 212; control 30 |
| radio to label | 8 | 7 | 7.4 | 8 | -0.6 | x 536..543 |
| radio option to next radio | 8 | 16.5 | 17.5 | 16 | +1.5 **outlier** | x 556.5..573 |
| Create to Cancel label (gap + text button padding) | 8 | 23.5 | 25.0 | 24 | +1.0 | x 417.5..441 |
| filter card to filter card | 5 | 8.2 | 8.7 | 8 | +0.7 | y 87..96, 176..184, 213..221.5, 250..258.5, 313..321 |
| filter card inner padding | 5 | 8 | 8.5 | 8 | +0.5 | x 67..75 |
| filter sidebar to grid | 5 | 15 | 15.9 | 16 | -0.1 | x 296..311 |
| thumbnail to thumbnail | 5 | 7.5 | 8.0 | 8 | -0.0 | x 477.5..485, y 224.5..232 |
| side card padding | 7 | 16 | 17.0 | 16 | +1.0 **outlier** | x 61..77 |
| side card to side card | 7 | 15.66 | 16.6 | 16 | +0.6 | y 328.0..343.66, line centroids (first pass read 17 from run edges) |
| toast edge to text | 10 | 12 | 12.8 | 12 | +0.8 | x 1001..1013 |
| note box edge to text | 10 | 11 | 11.7 | 12 | -0.3 | x 677..688 |
| timeline thumbnail to note | 10 | 8 | 8.5 | 8 | +0.5 | x 669..677 |
| segmented pill inset in track | 8 | 2 | 2.1 | 2 | +0.1 | y 197..199 |
| colour swatch gap | 5 | 4.8 | 5.1 | 6 | -0.9 | pitch 19.85 minus swatch 15.06 |

### Sizes: raw measurement, inferred value, residual

| Measurement | Shot | Raw px | CSS px (raw / 0.941) | Inferred | Residual | Region |
|---|---|---|---|---|---|---|
| top bar height | 1 | 47 | 49.9 | 50 | -0.1 | y 1..47 |
| top bar height | 4 | 47 | 49.9 | 50 | -0.1 | y 3..49 |
| top bar height | 9 | 48 | 51.0 | 50 | +1.0 **outlier** | y 2..49 |
| rail width incl. border | 1 | 47 | 49.9 | 50 | -0.1 | x 0..46 |
| rail width incl. border | 5 | 47 | 49.9 | 50 | -0.1 | x 6..52.5 |
| rail width incl. border | 9 | 47 | 49.9 | 50 | -0.1 | x 2..48 |
| table row height | 2 | 30.11 | 32.0 | 32 | -0.0 | 20 rows, y 136.33..738.46 |
| table row height | 3 | 30.12 | 32.0 | 32 | +0.0 | 14 rows, y 319.75..741.36 |
| table row height | 6 | 30.1 | 32.0 | 32 | -0.0 | 10 rows, y 138..439 |
| title input height | 1 | 30 | 31.9 | 32 | -0.1 | y 97..126 |
| primary button height | 1 | 30 | 31.9 | 32 | -0.1 | y 97..126 |
| search field height | 2 | 30 | 31.9 | 32 | -0.1 | y 62..91 |
| search field height | 3 | 30 | 31.9 | 32 | -0.1 | y 61..90 |
| text input height | 1 | 30 | 31.9 | 32 | -0.1 | y 386..415 |
| select height | 1 | 30 | 31.9 | 32 | -0.1 | y 228..257 |
| chip field height | 1 | 30.5 | 32.4 | 32 | +0.4 | y 269.5..299 |
| segmented control height | 3 | 30 | 31.9 | 32 | -0.1 | y 61..90 |
| modal input height | 6 | 30 | 31.9 | 32 | -0.1 | y 445..474 |
| modal button height | 6 | 30 | 31.9 | 32 | -0.1 | y 552..581 |
| nav item height | 8 | 30 | 31.9 | 32 | -0.1 | y 92..121 |
| segmented track height | 8 | 30.5 | 32.4 | 32 | +0.4 | y 197..227 |
| primary button height | 8 | 30.5 | 32.4 | 32 | +0.4 | y 700.5..731 |
| filter search height | 5 | 29.5 | 31.3 | 32 | -0.7 | y 58.5..87 |
| icon tab bar height | 5 | 30 | 31.9 | 32 | -0.1 | y 96..125 |
| title pill height | 10 | 29.5 | 31.3 | 32 | -0.7 | y 55..83 |
| segmented selected pill height | 8 | 26 | 27.6 | 28 | -0.4 | y 199..224 |
| tile height | 1 | 60 | 63.8 | 64 | -0.2 | y 183..242.5 |
| checkbox | 1 | 15.06 | 16.0 | 16 | +0.0 | border centres 14.06 apart plus one border, 4 boxes |
| checkbox | 4 | 15.03 | 16.0 | 16 | -0.0 | border centres 14.03 apart, 20 boxes |
| radio outer | 8 | 15.9 | 16.9 | 16 | +0.9 | x 520.3..536.2 |
| radio outer | 1 | 16 | 17.0 | 16 | +1.0 **outlier** | x 504..519 |
| radio inner dot | 8 | 5.5 | 5.8 | 6 | -0.2 | x 526..530 |
| chip height | 1 | 22 | 23.4 | 24 | -0.6 | y 274..295 |
| chip avatar | 1 | 19 | 20.2 | 20 | +0.2 | x 940..958 |
| Labs badge height | 1 | 19.5 | 20.7 | 20 | +0.7 | y 361..380 |
| New badge height | 4 | 14.5 | 15.4 | 16 | -0.6 | y 107..121 |
| rail icon pitch | 2 | 41.1 | 43.7 | 44 | -0.3 | y 118.4, 159.8, 200.5 and 606.5, 647.3, 689, 730 |
| top bar app cell width | 1 | 41.2 | 43.8 | 44 | -0.2 | x 150..191, 274..315 |
| list row pitch | 4 | 22.58 | 24.0 | 24 | -0.0 | 20 rows |
| list row pitch | 11 | 22.58 | 24.0 | 24 | -0.0 | 20 rows |
| checkbox row pitch (cards) | 1 | 26.31 | 28.0 | 28 | -0.0 | 4 rows |
| side card row pitch | 7 | 26.3 | 27.9 | 28 | -0.1 | y 217, 243, 269 |
| filter checkbox row pitch | 5 | 22.5 | 23.9 | 24 | -0.1 | y 337..359.6 |
| slider track height | 1 | 3.6 | 3.8 | 4 | -0.2 | y 446..449 |
| slider thumb | 1 | 14.5 | 15.4 | 16 | -0.6 | y 442..455 |
| status dot | 2 | 6.4 | 6.8 | 6 | +0.8 | x 68..74 |
| status dot | 3 | 6.6 | 7.0 | 8 | -1.0 | x 88..95 |
| colour swatch | 5 | 15.1 | 16.0 | 16 | +0.0 | x 115..130 |
| map cluster diameter | 4 | 30 | 31.9 | 32 | -0.1 | x 1031..1061 |
| map label height | 4 | 26 | 27.6 | 28 | -0.4 | y 324..349 |
| toast header height | 10 | 38 | 40.4 | 40 | +0.4 | y 659..696 |
| toast body height | 10 | 42 | 44.6 | 44 | +0.6 | y 697..738 |
| note box height | 10 | 42 | 44.6 | 44 | +0.6 | y 157..198 |
| small Save button height | 4 | 25 | 26.6 | 28 | -1.4 **outlier** | y 731..755 |
| icon ink, rail | 2 | 18.5 | 19.7 | 20 | -0.3 | bounding boxes 17..20 |
| icon ink, tiles and toolbar | 1 | 15.5 | 16.5 | 16 | +0.5 | bounding boxes 14..16 |
| thumbnail overlay label height | 5 | 37 | 39.3 | 40 | -0.7 | y 62..99 |
| thumbnail corner badge | 5 | 23 | 24.4 | 24 | +0.4 | y 199..222 |

### Radii: raw measurement, inferred value, residual

| Measurement | Shot | Raw px | CSS px (raw / 0.941) | Inferred | Residual | Region |
|---|---|---|---|---|---|---|
| primary button top left | 1 | 2.75 | 2.9 | 4 | -1.1 **outlier** |  |
| primary button bottom right | 1 | 2.75 | 2.9 | 4 | -1.1 **outlier** |  |
| checkbox, checked | 1 | 2.75 | 2.9 | 4 | -1.1 **outlier** |  |
| scope search | 1 | 4.5 | 4.8 | 4 | +0.8 |  |
| Labs badge | 1 | 4.5 | 4.8 | 4 | +0.8 |  |
| modal top left | 6 | 4.25 | 4.5 | 4 | +0.5 | white on scrim, best contrast |
| modal top right | 6 | 4 | 4.3 | 4 | +0.3 |  |
| modal bottom left | 6 | 4.75 | 5.0 | 4 | +1.0 **outlier** |  |
| modal bottom right | 6 | 4.25 | 4.5 | 4 | +0.5 |  |
| modal input | 6 | 3.75 | 4.0 | 4 | -0.0 |  |
| disabled button | 6 | 3 | 3.2 | 4 | -0.8 |  |
| cancel button | 6 | 3.75 | 4.0 | 4 | -0.0 |  |
| search field | 2 | 3.75 | 4.0 | 4 | -0.0 | low contrast, fit error 2.7 |
| search field | 3 | 3.5 | 3.7 | 4 | -0.3 | low contrast, fit error 1.2 |
| checkbox, sensor table | 3 | 3.25 | 3.5 | 4 | -0.5 |  |
| primary button | 8 | 4 | 4.3 | 4 | +0.3 |  |

### Layout widths (viewport dependent, not snapped)

| Measurement | Shot | Raw px | CSS px | Region |
|---|---|---|---|---|
| builder card width | 1 | 420 | 446.3 | x 62..481 |
| title input width | 1 | 345 | 366.6 | x 62..406 |
| Create button width | 1 | 68.5 | 72.8 | x 414..482 |
| tile width | 1 | 59 | 62.7 | x 77..135 |
| search field width | 2 | 232 | 246.5 | x 58..289 |
| search field width | 3 | 233 | 247.6 | x 56..288 |
| scope search width | 1 | 233 | 247.6 | x 513..745 |
| device table column pitch | 2 | 159.3 | 169.3 | x 145, 314, 474, 633, 792, 952, 1111 |
| device table Name column offset | 2 | 87 | 92.5 | x 58..145 |
| sensor table column pitch | 3 | 127 | 135.0 | x 505..1140 |
| modal width | 6 | 320 | 340.1 | x 517..836 |
| modal height | 6 | 458 | 486.7 | y 142..599 |
| settings nav width | 8 | 206 | 218.9 | x 44..250 |
| form label column | 8 | 240 | 255.0 | x 281..521 |
| form input width | 8 | 326 | 346.4 | x 522..847 |
| filter sidebar card width | 5 | 229 | 243.4 | x 67..296 |
| thumbnail size | 5 | 166.5 | 176.9 | x 311..477 |
| side panel card width | 7 | 263 | 279.5 | x 61..323 |
| toast width | 10 | 342 | 363.4 | x 1001..1342 |
| timeline thumbnail width | 10 | 200 | 212.5 | x 469..668 (height 113) |
| note box width | 10 | 373 | 396.4 | x 677..1049 |

### Type scale: candidate sizes

Ink height (raw px, bounding box of the glyphs) of strings without descenders, reference against Lato at each candidate size, same code and threshold.


Body, table, titles, buttons (n = 16; reference mean 10.06 raw px):

| Candidate size | Mean ink height in Lato | Mean abs. residual to the reference | Mean signed residual |
|---|---|---|---|
| 11 px | 7.00 | 3.06 | -3.06 |
| 12 px | 8.63 | 1.44 | -1.44 |
| 13 px | 8.63 | 1.44 | -1.44 |
| 14 px | 10.00 | 0.06 | -0.06 |
| 15 px | 10.00 | 0.06 | -0.06 |
| 16 px | 11.00 | 0.94 | +0.94 |

Labels, helper text, breadcrumb (n = 7; reference mean 8.43 raw px):

| Candidate size | Mean ink height in Lato | Mean abs. residual to the reference | Mean signed residual |
|---|---|---|---|
| 11 px | 7.00 | 1.43 | -1.43 |
| 12 px | 8.57 | 0.71 | +0.14 |
| 13 px | 8.57 | 0.71 | +0.14 |
| 14 px | 10.00 | 1.57 | +1.57 |
| 15 px | 10.00 | 1.57 | +1.57 |
| 16 px | 11.00 | 2.57 | +2.57 |

Per string (reference raw px): Name 10, Status 10, Model 10, Online 10, Kitchen 11, Action 10, Include 10, Face ID 10, Person 10, Vehicle 10, Animal 10, Default Content 10, Name 10, Locations 10, Custom 10, Model 10, Receivers 8, Match Confidence 8, Username 8, Password 8, DS-2CD2183G2 9, Access 3.0 9, Alarm 9.

Neither table decides alone. For body text 14 px and 15 px fit the ink height equally (the heights are whole pixels), and for small text 12 px and 13 px. The string widths decide: Lato is 4.7 % too wide at 14 px and 11.6 % at 15 px; small strings are 4.3 % too wide at 12 px and about 12 % at 13 px. The scale is therefore 14 px and 12 px. No third size occurs in the measured views.

Line heights have little evidence, because almost all text is a single line centred in a fixed-height control:

| Text | Shot | Line pitch, raw px | CSS px | Candidates and residual | Inferred |
|---|---|---|---|---|---|
| 12 px paragraph in the modal, two lines | 6 | 15.5 | 16.5 | 14: 2.5, 16: 0.5, 18: 1.5, 20: 3.5 | 16 |
| 12 px links in the settings navigation, two lines | 8 | 18.5 to 19 | 19.9 | 16: 3.9, 18: 1.9, 20: 0.1 | 20 (the links are a list, not a paragraph) |
| 14 px note in the timeline, two lines | 10 | 18.5 to 19 | 19.9 | 16: 3.9, 18: 1.9, 20: 0.1, 24: 4.1 | 20 |

### Outliers explained

| Measurement | CSS px | Snapped to | Explanation |
|---|---|---|---|
| Search to first list checkbox, last list checkbox to panel edge (shot 1) | 13.3, 13.5 | 12 | These rows carry a 20 px icon, so the row is 20 px high and the 16 px box sits 2 px inside it: 12 + 2 = 14. Modelled that way in `.check-list--rows`; residual 0.6 |
| Select All to card edge, side card padding | 17.0 | 16 | Measured to text ink; includes the side bearing of the glyph |
| Modal Cancel to Proceed, modal input to next label | 9.0, 9.2 | 8 | Counted between two blurred fills; the common +0.5 to +1 bias |
| Radio option to next radio | 17.5 | 16 | Measured from text ink to the ring; includes the glyph bearing |
| Top bar height, shot 9 | 51.0 | 50 | One raw px more than in shots 1 and 4; shot 9 is a WebP frame with a soft top edge |
| Radio outer, shot 1 | 17.0 | 16 | Bounding box of an anti-aliased ring; the ring-centre measurement in shot 8 gives 16.5 |
| Small Save button, shot 4 | 26.6 | 28 | Single measurement on a WebP frame at the bottom edge; kept as an estimate |
| Radii of 2.9 (primary button, checked checkbox, shot 1) | 2.9 | 4 | Circle fit on small shapes in shot 1; the same button gives 4.3 in shot 8, and shots 2, 3 and 6 give 3.2 to 5.0 |
| Modal bottom left radius | 5.0 | 4 | The other three corners of the same modal give 4.3 to 4.5 |
| Side card to side card (shot 7) | 16.6 | 16 | First read as 18.1 from run edges; re-measured with line centroids (328.0 and 343.66). No longer an outlier |

### Colour clusters

Colours were sampled as the median of a patch on the PNG screenshots (1, 2, 3, 6, 8, 10); WebP frames (4, 5, 7, 9, 11) were used only where nothing else shows the colour. One hex per cluster:

| Token | Hex | Samples (shot: value) | Notes |
|---|---|---|---|
| `--color-surface-page` | `#ffffff` | 1, 2, 8: `#ffffff` | |
| `--color-surface-bar` | `#f4f4f7` | 1, 2, 3, 8, 10: `#f4f4f7`; 4, 5: `#f5f4f7`; nav selected row 8: `#f4f4f7`; segmented track 8: `#f4f4f7` | Three components share one value |
| `--color-surface-control` | `#f6f6f6` | 1, 2, 3, 5, 10: `#f6f6f6`; 8: `#f6f5f8` | |
| `--color-surface-chip` | `#f2f2f2` | 1: `#f2f2f2` | Single sample |
| `--color-surface-hover` | `#fbfbfb` | 3 (row under pointer): `#fbfbfb`; 6 (Cancel button): `#fbfbfb` | |
| `--color-surface-header` | `#eef0f2` | 10: `#eef0f2` | Single sample |
| `--color-surface-selected` | `#e6f0ff` | 2: `#e6f0ff` twice | Equals the accent at 10 % on white exactly |
| `--color-border` | `#eeeeee` | 51 one-pixel lines (table rows, cards, tiles, panels, inputs, segmented controls) integrate to `#e9e9e9` to `#f5f5f5`, median `#eeeeee` | A 1 px line at this scale is blurred; the value is the integrated darkness of the line profile divided by the scale |
| `--color-border-control` | `#c0c0c0` | checkbox outline, 4 boxes: `#bcbcbc` to `#c1c1c1`; radio: `#a9a9a9`, `#b4b4b4` | Estimate from blurred lines |
| `--color-text-primary` | `#212327` | title text darkest pixel 1: `#222222`; 10: `#1f1f1f`; colour swatch "black" 5: `#212327` | |
| `--color-text-secondary` | `#50545a` | darkest pixels of table text 2: `#505254`, `#515357`, `#525254` | Darkest stroke pixel; thin strokes never reach the true colour, so this is an upper bound in lightness |
| `--color-text-tertiary` | `#808388` | field label 6: `#808185`; small label 1: `#888788`; icons 2: `#86888c` | |
| `--color-text-placeholder` | `#bdbdc0` | placeholder 1: `#c6c6c8`; 2: `#c8c7ca` | Estimate; see the table of estimates |
| `--color-accent` | `#006fff` | 1: `#016ffe`, `#016cfd`, `#0072ff`; 3: `#0171fc`; 4: `#0170ff`; 8: `#006ffa` | |
| `--color-accent-disabled` | `#cce2ff` | 6: `#cce2ff` | Equals the accent at 20 % on white exactly |
| `--color-accent-subtle` | `#e6f0ff` | 2: `#e6f0ff` | Accent at 10 % |
| `--color-accent-line` | `#99c5ff` | timeline line 10: `#92aad0` to `#98afd3` | Snapped to the accent at 40 %; the measured line is greyer, which may be blur from the neighbouring image |
| `--color-status-success` | `#3bcc66` | 2: `#3bcb6a`; 3: `#3fca68`; 10: `#3bcc65`; 5: `#3ccc67` | |
| `--color-status-danger` | `#f03c3e` | 5 (swatch): `#f03c3e`; red text 3, most saturated pixel: `#e34d51` | |
| `--color-status-warning` | `#f5a623` | 5 (swatch): `#f5a623`; battery icon 3: `#e8b059` | |
| `--color-series-2` to `-5` | `#a151e0`, `#46c7ff`, `#aed124`, `#c5ab16` | series checkboxes, shot 3 | `--color-series-1` is the accent (header checkbox `#0272fe`) |
| `--color-scrim` | `rgba(0,0,0,0.64)` | page under scrim 6: `#5d5d5d` (white in shot 2); top bar under scrim: `#585858` (`#f4f4f7` in shot 2) | Solving both pairs gives black at alpha 0.635 and 0.639 |
| `--color-surface-inverse` | `#2b2c2d` | map label 4: `#2b2c2d` | |
| `--color-surface-inverse-soft` | `#52565b` | map cluster 4: `#52565b` | |

The neutral ramp is coherent: `#ffffff`, `#fbfbfb`, `#f6f6f6`, `#f4f4f7`, `#f2f2f2`, `#eef0f2`, `#eeeeee`, `#c0c0c0`, `#808388`, `#50545a`, `#212327`. The blue states are tints of one hue: 100 % `#006fff`, 40 % `#99c5ff`, 20 % `#cce2ff`, 10 % `#e6f0ff`.

A dark surface appears only in shot 9 ("add to case" panel over video): header about `#1a1a1a`, input about `#2f2e31`, selected row about `#28313c`. These are WebP samples over a video and are not tokens.

## Foundations

### Spacing

| Token | Value | Used for |
|---|---|---|
| `--space-0-5` | 2 px | Inset of the selected pill in a segmented track; slider to its label |
| `--space-1` | 4 px | Icon to title, chip inset, gap inside a badge, rail item gap |
| `--space-1-5` | 6 px | Field label to input (modal) |
| `--space-2` | 8 px | Gap between cards, tiles, controls and buttons; input padding; checkbox to label |
| `--space-3` | 12 px | Gap between checkbox rows; toast and note padding; rail top padding |
| `--space-4` | 16 px | Page padding; card padding; card header to content; gap between form rows and radio options |
| `--space-5` | 20 px | Modal padding; modal fields to buttons |
| `--space-6` | 24 px | Modal picture to caption |
| `--space-row` | `--space-1` (4 px) | Between the controls of one group (Grouping and spacing) |
| `--space-group` | `--space-5` (20 px) | Between two groups; each side of a section's divider |

### Grouping and spacing

Space says what belongs together. Controls that belong to one setting or one topic sit close; separate groups sit clearly further apart, so a reader sees the groups before reading a word.

- **One group, tight: `--space-row` (4 px).** A group is the controls of one setting or topic: a label and its control, a control and its note, a checkbox and the slider it turns on, a switch and its note, a list of related switches. Two switches that belong together sit on their 32 px lines 4 px apart.
- **Between groups, apart: `--space-group` (20 px).** A setting with its own label ("Labels", "Picture", "Live quality") is a group of its own, and so is a switch that is about something else. The gap between groups is always clearly larger than the gap inside one: never the same gap for both, and never a larger gap inside a group than around it.
- **A line that belongs to an item sits tight under it** (a detail line sat closer to the next row's name than to its own). A detail or a note under a row is at most `--space-row` from it, and the space to the next item is always larger than the space above the detail. A flex `gap` that spaces things side by side must never become the gap above a wrapped detail line: set `row-gap` on its own (the `UsageBar` popover sets it to 0).
- **A named section: a divider and a heading.** When groups share a name ("This browser", "For everyone"), the section starts with a 1 px divider, `--space-group` above and below it, and a bold 12 px heading in the label colour, 8 px over its first group.
- **A card is `--space-4` (16 px) from its content, top and bottom** (the title had 12 px above it with nothing there, on 8 px of padding). The card's padding is the only space above its title: the title has no top margin of its own. Its sides keep `--space-5`, and a phone gives it `--space-4` all round. A plain group (`variant="plain"`, no card) keeps 12 px over its title.
- **A setting's label is on the left and its control on the right**. This holds at every width: the 300 px label column on a wide page, and the compact row in a side panel (a camera's settings, `CompactRows`) and below 1024 px, where the control sits at the right end of the label's line. Only when it cannot fit beside the label without overflowing does the row become label on top, control under it from the left; `SettingRow` measures this itself. Never put a switch, a select, a number field or a segmented choice under its label. Only a control too wide to sit beside a label (a slider, a table, a tree, a list of radios) goes under it at the full width: `SettingRow` `wide`, which `ChoiceSetting` sets for `look="radios"`.
- **A switch with its words in a panel of options has its words on the left and the switch at the right end of the line** (Live's View options): `Switch` `labelPlacement="start"`, its (i) right after the words. Every switch of View options is drawn this way.
- **Explanations are (i) tips, never text**. What a setting, a group or a section is for goes into an `InfoTip`: `info` on `SettingRow`, `SettingGroup`, `SettingSubheading` and `Group`, `after` on `Switch` and `Checkbox`, an `InfoTip` after a button. Visible text under a control, a heading or a group is only a value, a state or a warning ("None set for this camera", "High quality ≈ 4.3 days", "Not tested yet", "Alert follows the global setting"), one short line. A paragraph that explains, a `SettingNote` of help, a group `description` or a collapsible `description` that explains are wrong: move them into the tip.
- **A minor warning stays on its own settings card**. A condition that limits only one feature, such as push to Apple devices while the box has no contact e-mail, is a warning `Callout` on that feature's card in Settings, shown only while it holds, one short line. No banner, badge or warning on other screens. When the feature's own action then fails, its message says why.
- **A duration is typed as a number and a unit**. `DurationSetting` (in `web/src/screens/settings/fields.tsx`) is a number field `3 × --size-control` wide (`--number-field-width`) and a `Select` of sec, min and hours, `--space-row` apart; the value is kept in seconds. It shows the largest unit that keeps the value whole (600 is "10 min", 90 is "90 sec"), never rolls the unit over while someone types, and picking another unit keeps the number ("10" and sec is ten seconds). A setting that is a length of time uses it rather than a fixed unit. Its steppers and arrow keys roll into the next unit: 1 min down is 59 sec, 1 hour down is 59 min, 59 up is 1 of the larger unit (`NumberField` `onStep` and `canStep`); typing never rolls.
- **A slow reading from a camera is kept and can be refreshed**. What is read from the camera over ONVIF (a stream's encoder in the Streams tab) is kept in the tab for ten minutes (`ENCODER_READ_FOR_MS`). Above it one line says when it was read ("Read from the camera at 12:03") with a `Refresh` link that reads it again.
- **A multi-select list with an "all" is a tree**. Every camera filter is a `CheckboxTree` with one parent, "All cameras", over the cameras (`CameraFilterGroup`), as the event types are a tree under their groups: never an "All" checkbox as a sibling row, which reads as one more item. In the camera tree ticked is shown: with no camera filter every camera and the parent are ticked, some ticked shows those, and none ticked shows no camera (an empty `camera=` in the address, with a short empty state, "No camera chosen"); all ticked again is no filter. There is no plain line over the camera tree. The Logs event type tree follows the same rule: with no filter every group and kind is ticked, some ticked shows those, none ticked shows nothing (an empty `group=` in the address, with "No event type chosen"), and all ticked again is the clean address. There is no plain "All event types" line. Rows take the tree's size (`--size-list-row`, 44 px on touch) for the parent and the children alike.
- **No margins of their own.** Screens build the stack from the classes or components below; they do not set margins or gaps between controls.

Classes in `components.css`: `.groups` > `.section` (with `.section__title`) > `.group` (with `.group__label`). `.groups` is the one stack, `--space-group` apart: it holds named sections, or groups with no section name (a dialog's form: each field, its label and its control, is a group, so the fields are `--space-group` apart). It replaced `.sections`, which was the same stack. React: `Groups({ref?})`, `Section({title})` and `Group({label?, info?})` in `web/src/components/Grouping.tsx`; `Switch` takes `after` for the (i), as `Checkbox` does. The settings rows (`SettingRow`, 48 px rhythm) follow the same rule in a two-column form, label left and control right: each row is a group, and a `SettingSubheading` names a section.

### Radii, borders, shadows

| Token | Value | Evidence |
|---|---|---|
| `--radius-control` | 4 px | 17 circle fits, 2.9 to 5.0 px (shots 1, 2, 3, 6, 8) |
| `--radius-round` | 999 px | Radio, status dot, slider thumb, map cluster |
| `--border-width` | 1 px | Every line integrates to about one CSS px of `#eeeeee` |
| `--shadow-card` | none | Shot 1: pixels just outside the card border are `#ffffff` |
| `--shadow-pill`, `--shadow-toast`, `--shadow-modal` | see `tokens.css` | Estimates |

### Motion

| Token | Value | Evidence |
|---|---|---|
| `--motion-switch-fade` | 150 ms | Owner's request (2026-10-25): a switch between HQ and LQ fades from the old picture to the new one, never through the tile's background. Applied as a CSS animation or transition; under `prefers-reduced-motion` the picture is swapped in one step. Not measured from references. |
| `--motion-arrive` | 400 ms | Owner's request (2026-10-27): a search result that comes in while the list is open fades in and slides down a step, with no banner to click. Under `prefers-reduced-motion` it does not move. Not measured from references. |
| `--motion-arrive-glow` | 1600 ms | The accent highlight on that result, fading out, so the change is seen; kept under reduced motion (it does not move). Not measured from references. |
| `--motion-hover-grow` | 180 ms | Owner's rule (2026-10-27), below: hover and focus feedback grows and shrinks back with a scale transition of this length, with an `ease`. Under `prefers-reduced-motion` the size changes in one step. Not measured from references. |
| `--scale-hover-grow` | 1.2 | How much a timeline mark's pill grows on hover, focus, or while its dialog is open. |
| `--scale-picture-grow` | 1.8 | How much a timeline event picture grows on hover or focus, so it can be looked at closely. It grows away from the scale and stays within the strip's length. |
| `--scale-result-grow` | 1.5 | How much a Search result's picture in the grid grows on hover or focus. Less than the timeline's, because a card is already large. A row's small picture grows by `--scale-picture-grow`. Either one stays inside the results' visible box: it grows away from the edge it is near, and grows less when the box has no room for the full size. |
| `--motion-sheet` | 200 ms | A phone sheet that slides up from the bottom edge and back down, with an `ease` (the Live grid's Timeline sheet used it until phone layout v2, 2026-10-28; kept for the next sheet). Under `prefers-reduced-motion` it appears and goes in one step. Not measured from references. |
| `--motion-playhead-away` | 150 ms | Owner's request (2026-10-27): when the playhead is scrolled out of the visible part of the timeline, a compact pill in its colour, with a chevron its way and the playing time, fades and slides in at the edge it lies beyond (top or bottom, or right or left on a scale on its side). A press glides the view back. Under `prefers-reduced-motion` it fades without the slide. Its own token, not `--motion-switch-fade`, which is for pictures. Not measured from references. |
| `--motion-skeleton` | 1400 ms | Proposed (2026-10-30) with the Skeleton the owner asked for, pending his read: the duration and the sweep are not his. A skeleton stands where event data is on its way. Its lighter band sweeps left to right once in this time, linear, and again while it waits. Under `prefers-reduced-motion` it is a still block. Not measured from references. |

### Owner's rules: timeline marks

- **Timeline marks share one pill size.** Every event mark on the time scroller is one rounded pill of `--size-mark-pill` (18 px) high and at least `--size-mark-pill-width` (32 px) wide, with `--radius-round`, a `--border-width` border in `--color-border-control` and `--color-surface-raised` behind it. A single event shows its kind's glyph in it, and a fold shows its count and source swatches ("5 ○"). A single event is never a bare glyph.
- **Hover feedback grows and shrinks (scale), never pulses.** A mark's pill, an event picture or a Search result's picture under the pointer or the focus grows by a scale transition (`--motion-hover-grow`, to `--scale-hover-grow`, `--scale-picture-grow` or `--scale-result-grow`) and shrinks back the same way when the pointer or the focus leaves. No keyframe pulses, no glow. This replaces the retired `--motion-lit`, `--ring-lit` and `--glow-lit`.
- The line from a mark to its picture in the open strip is a plain line, with no icon on it.
- **The grid's timeline marks Alerts only**: the event types each camera counts (`events.counted`, read for every user through `GET events/counted`), never plain detections, with the same pills, preview, dialog and picture strip as one camera's timeline. Marks of several cameras at one moment fold into one count pill; the preview, the dialog and each picture name their camera, and "Play from here" opens that camera at the event. View options › This browser › "Timeline events" holds Off / Alerts (the default) and the shared camera tree (ticked is shown). The one-camera timeline always shows all of its camera's detections.
- **The open picture strip moves like the scale**: a plain wheel pans with the glide, Ctrl+wheel zooms, a drag or a touch pans; a click on a picture still plays it, and a drag begun on one plays nothing.
- **The zoom between − and + is a slider** (`ZoomSlider`): coarse at the left, fine at the right, with the span it shows ("1 h") after the track. Drag the thumb or press the track; the wheel over it zooms with no Ctrl (up is in); the arrows, Page Up and Page Down (two levels), Home (coarsest) and End (finest). Every change is the buttons' eased zoom, anchored at the playhead. `--size-slider-track` and `--size-slider-thumb`, and the row is `--size-list-row` (44 px) high on a coarse pointer.
- **A playhead out of view leaves a pill at the edge**: a `--size-badge` pill in `--color-accent-fill` with a chevron its way and the playing time, at the top or bottom of a standing scale, the right or left of one on its side, over the scale and never over the zoom or LIVE. A press or Enter glides the view back with the wheel's easing; it fades and slides in over `--motion-playhead-away`. Its name is "Playhead at 13:31:55, above. Go to playhead".
- **A band over a stretch of time (offline, disconnected) shows its label once, centred in the band's visible part; it follows the view and is never repeated**. Where Bullseye was down (`system`/`bullseye_offline`: every camera's timeline and the grid's) or a camera was disconnected (`system`/`camera_offline`: that camera's timeline only), a band of `--color-surface-offline` spans the whole timeline body, from the time labels across the coverage line to the far edge of the marks and the pictures (and the gap chip's column), quieter than the footage, under all of them and never taking a press (`OfflineBandFills` in the scroller's track row, `web/src/screens/timeline/offlineBands.module.css`). Footage inside a band cuts it, and it is drawn only where the coverage is known. Its words ("Lost power", "Stopped", "Updated", "Stopped unexpectedly", "Camera disconnected") are `--font-size-sm`, `--font-weight-bold`, in `--color-text-primary`, beside the coverage line on the pictures' side (on the scale's side while no pictures are open), centred along the time axis in the band's part on screen (`labelTop`; owner: "in the center"), standing up or on its side, staying centred in whatever part is visible as the view moves. On the scale's side (no pictures beside it) the words move from the centre to the nearest gap between two time labels, so they never hide a time label (the centre stays when no gap fits). The words never cover the playhead's pill or a gap's chip, nor they the words: where they would, the words move the least distance that clears them, inside the band's visible part. The words lie on a `--radius-round` pill of the band's gray, over the marks and the event pictures (never hidden by a picture beside the band), under the playhead, and take no press; a band shorter than its words is a thin row with its words level with its middle.

### Owner's rules: phone layouts of Live and Playback

For a phone held upright (`PHONE_UPRIGHT_QUERY`: up to 599 px wide, portrait). The tablet and the desktop keep their layouts; a phone held sideways keeps the picture full screen with the controls on a tap. Nothing scrolls sideways but the strips (the Alert chips, the Alert pictures, the camera strip) and the scale.

- **One camera is, top to bottom** (v3: "it has 2 rows of controls - it should be 1"): the picture at the full width at its 16:9, one row of controls, then the time scroller standing up in the rest of the height down to the bottom bar. No camera strip unless View options show it (`stageStrip`).
- **No name row** (the name "can be removed on mobile"): the camera's name is not shown; its heading stays in the page, read out only, and takes the focus when the camera opens. The picture's zoom button is not shown either: a pinch on the picture zooms, a double tap toggles it (the button stays mounted out of sight, so the level is still said). Plain live and Playback show nothing over the picture (the timeline has the time). Live but not plainly live, the status dot and the state's words (the tile's own: "Catching up…", "Connecting…", "Reconnecting…" and so on: the overlay "does show when live ... whether the camera is live or catching up") are a small label at the picture's top left (`data-words`), cut with an ellipsis, with "Try again" where the tile offers it: the one label that lies over the picture. Notes are read out, not shown.
- **The row of controls is one row and never wraps** (`--size-touch` high, and `--stage-bar` is that one row): back a step, play/pause, forward a step, the speed, "Hold to talk" (live only, for a camera that takes the voice and a user with talk), the speaker, full screen, then "⋯" (`StageOverflow`) at the end, spread evenly with no fixed gap, each a 44 px target (the steps at least `--size-control` wide, their text `--font-size-sm` as the speed's, `--space-0-5` at their sides), `--space-1` from the row's ends so that all eight fit at 360 px with the widest steps. PTZ (a PTZ camera) is the first control in the tray of "⋯": a ninth target would not fit. The steps are Playback's own (`stepping.ts`, 10 s unless the browser chose another); live, the step back plays the recording that far back and forward is disabled. **The speed** shows the current speed ("1×"); a tap opens a small menu of 1×, 2×, 4× and 8× only (`PHONE_SPEEDS`; the desktop keeps `SPEEDS`, 0.25× to 16×), and a speed it does not offer (chosen by a key) shows as the nearest one it does (`nearestPhoneSpeed`). Live it stands there dimmed at 1×, so the row is the same in both. The grid's Playback bar on the phone has the same speed button and menu. The PTZ button, Click to move and Presets while PTZ is on, clip, add to case, debug, help, LQ/HQ and the timeline's event filter are behind "⋯", in a tray that opens over the picture from the row's right end and stays on the screen, its controls `--space-row` apart, kept mounted while it is shut. Escape in a popup of the tray (Help) shuts that popup only. **The speaker** (the mute, Task 13) stands in the row before full screen, a `--size-control` square (44 px on a touch screen) like the others; a camera with no audio input has none, and the row still never wraps at 360 px (the narrowest phone `phoneLayout.spec.ts` checks). On a touch screen it only mutes and unmutes: there is no volume slider, and the phone's own buttons set the level (an iPhone ignores a page's volume). One tile plays at a time, and nothing remembers the sound across reloads.
- **Full screen** is always on the row, never in "⋯". It shows the picture alone, filling the screen, and turns the screen to landscape where the browser allows (`screen.orientation.lock`, a refusal ignored); on an iPhone, where only a video goes full screen, it is the video's own. The same button (then "Leave full screen"), Back or Escape leave. The rows lie over the picture's foot and fade after a few seconds without a touch, as a phone held sideways has them. The style sheets follow the figure's `data-full`, which (with the landscape lock and the fade) is set only when full screen is asked for on a phone held upright: the tablet and the desktop keep their full screen, the bar under the picture, as before.
- **Keyboard shortcuts** is an icon button with Lucide's `Layers2`, two overlapping rounded sheets (like the Apple Shortcuts app's mark), not a "?" character; its name and title stay "Keyboard shortcuts".
- **The standing scroller** is the full width with no card frame and no header row and no row of its own above the scale: LIVE (filled while live; now is at the top, the time runs down), one zoom button that opens the zoom slider (a pinch zooms too) and one calendar button that opens the day picker (the first was taken: the same size and look as the zoom button, never a chip in the app's top bar, the date read out in its name, not shown, as the labels and the pill show the time), the scale on the left as wide as its widest time label and no wider (at least `--size-phone-scale`, 72 px, starting right under the row of controls: the zoom, the calendar and LIVE lie over its top right in that order, top to bottom, where the pictures leave the strip empty, so that they cover no label, pill or picture; a gap's chip lies in the free column at the right edge, right-aligned under LIVE, level with the moment but never over LIVE, the zoom, the calendar, a label, the pill or a picture ("next" over the time)), so the coverage bar stands right beside the labels with the marks after it; the event pictures in the rest, always open, each joined to its mark, `--space-group` (20 px) right of the scale, `--size-phone-picture` (160 px) wide at 16:9 (owner: "the pictures bigger, as there is plenty of space"; capped so that three or four show at once, as in his reference; never narrower than `STRIP_THUMB_PX`, 96 px), merged into "+N" only where two would really overlap; the scale runs down to the scroller's foot: no date row under it, and a round `--size-touch` Live button lies over the scale's bottom right, in the free column right of the pictures, while not live; a gap's chip stays above it.
- **The Live grid is, top to bottom** (v2; 2026-10-30): the strip of recent Alerts, a "Cameras N" heading, then the cameras in one column (Auto's count on a phone; a count chosen under View options still wins). No timeline is in sight and no button opens one (`gridScroller: 'hidden'`) unless the switch below shows it; the scroller stays mounted off the screen and inert (`GridTimelineDock`), because the grid's Playback reads its footage. With the timeline out of sight, the grid's Playback bar has Back to live. The Alerts and the cameras are two groups, `--space-group` apart.
- **Two choices of this browser** (View options › This browser, a phone held upright only, one group of two switches, both off by default; `livePrefs`): "Timeline in multi-view" shows the grid's timeline (below); "Other cameras strip" brings back the camera strip over one camera. The grid playing a recording (Recordings) shows its timeline whatever the switch says, since there is no other way to move in time there. The tablet and the desktop keep their layouts whatever these say.
- **The grid with its timeline** (`gridScroller: 'phoneVertical'`), top to bottom: the cameras as a compact block of small tiles in two columns (Auto's count here; a count chosen under View options still wins), at most 40% of the height under the header and scrolling inside itself; in Playback the grid's bar on one row under it, spread evenly as one camera's row (its time read out, not shown: the scale's playhead pill shows it); then the one-camera view's standing scroller (the same component and chrome, never a second scale) in the rest of the height down to the bottom bar, full width: the time labels left with the bar beside them, the Alerts as pictures right of it (`useGridEventMarks`, the page's one reading of today's Alerts), the zoom, the calendar and LIVE at the top right with a gap's chip under LIVE, and the round Live button over the scale's bottom right, a pinch to zoom and a drag that previews on the tiles. Nothing lies over the block: the Alert chips and strip are left out while it shows (`alertsOverGrid`), since the scale's pictures show the Alerts; and the "Cameras N" heading is read out, not shown. With the timeline off both are as before. **"System status"** is the first row of the header's "⋯" on every phone held upright, with the timeline or without, opening the same cards in a sheet, never a row in the page (the row took the cameras' room). The grid has no bar with a "⋯" while live, so the scale's event filter stands beside its zoom button. Block, bar and scale are `--live-gap` apart, as the one-camera view's groups. **A tile of the block** (owner: the name card is redundant on a phone, only the live state matters) has one small caption row, as one camera's name row: the status dot, the name in `--font-size-sm` cut with an ellipsis, and the state's words only while live but not plainly live ("Catching up…", "Connecting…", "Waiting for camera"…; `data-words`). Playback shows the dot and the name only, and "No picture" is read out, not shown (the scale's gaps show it). The whole tile is the target: a tap anywhere on it opens the camera at the current time; the name is no finger-high link there, and the tile has no Sub/Main switch (it took the tap at a small tile's centre; one camera keeps its own choice of stream). No timeline ever lies on its side on a phone held upright.
- **The zoom button's panel** on the standing scale (one camera and the grid) holds −, a slider whose track a finger can drag (at least four chips wide, `--size-touch` high on a coarse pointer) and +.
- **Alert chips:** at the top of the header's "â¯" sheet, above its rows, wrapping onto more lines as needed; with no Alert today there are none. The header keeps its title. One chip per Alert type (a source and its kind, never merged by their words: two sources with a "Person" are two chips) with today's count, the most first, `--size-control` high (`--size-touch` on a coarse pointer), `--radius-round`, the kind's glyph before its words. A chip pressed (accent border on `--color-accent-subtle`) filters the strip to its type; pressed again, every type. "Today" is the box zone's day. The Alerts are the grid timeline's (`GET events/counted`, `useGridEventMarks`); when its search stops at its cap before it reaches back past midnight the counts read "12+".
- **The Alert strip** is today's Alerts newest first in one row that scrolls sideways, each picture `--size-alert-picture` (128 px) wide at 16:9 with its time under it (the picture's own time chip is left out), through the app's one still loader (`StillImage`). A tap opens that camera at the event, as "Play from here" does. With none: "No alerts today." The strip keeps its height from the first paint, so the cameras under it never move as the Alerts arrive.
- **A grid tile's label on a phone**: the name at the label's top with no space above it, the state `--space-0-5` under it, the label's box `--space-1-5` (6 px) of padding. The name is no finger-high link there: the whole tile opens the camera.

### Owner's rules: control-bar buttons and menus

On the PTZ controls of the Live view.

- **An icon button of the bar is a `--size-control` square, its `--size-icon` glyph centred in it**, whether it is a plain button or one with a menu (`StageMenuButton` with `icon`). Only a button that shows text (a step, a speed) is wider, for its longest label. Icons of one row line up on one centre line.
- **The speaker and its volume slider**. The speaker (`SpeakerButton`, `web/src/audio`) is an icon button of the bar, a `--size-control` square (44 px on a coarse pointer, as the bar's other icon buttons): Lucide `VolumeX` while muted or at no volume, `Volume2` in `--color-accent` while the sound is on. In the one-camera view it is the bar's mute (`data-slot="speaker"`): right after play/pause on a wide bar, live and Playback alike; on a phone held upright, in the one row before full screen. A grid tile has it in its bottom left corner on `--color-thumb-overlay`, shown on hover and focus like the Sub/Main switch and kept while the sound is on. A camera without an audio input has no speaker; sound that cannot play is the button disabled, its reason the tooltip. With a mouse (`pointer: fine`), resting on the speaker or focusing it from the keyboard (`:focus-visible`; a tap on a touch screen laptop does not) opens the volume slider **standing up** above it (below it where the tile or the screen has no room above): the design system's slider turned upright, a `--size-slider-track` (4 px) track with `--radius-round`, filled from the bottom in `--color-accent` over `--color-border`, a `--size-slider-thumb` (16 px) round thumb, `6 × --size-slider-thumb` (96 px) tall, on `--color-surface-raised` with `--radius-card`, `--shadow-popover` and `--space-2` above and below. It is a native range named "Volume", so the arrows, Home and End work. It stays open while the pointer is on the button or the slider or the focus is in them, and closes `TIP_CLOSE_DELAY_MS` (200 ms) after they leave; Escape closes it. The level is one for every tile (only one plays) and this browser remembers it (`bullseye.audio.volume`); whether a tile is unmuted is never remembered. At 0 the glyph is the muted one but the tile keeps its turn; raising it from 0 on a muted tile turns the sound on. A touch screen has no slider.
- **Hold to talk** (Task 19, D15). `TalkButton` (`web/src/audio/talk`) is an icon button of the bar beside the speaker, a `--size-control` square (44 px on a coarse pointer) with Lucide `Mic`. It is live only, never in Playback: right after the speaker on a wide bar, and before the speaker in a phone's one row (`data-slot="talk"`). A camera whose `talk` is not `supported`, or a user without the `talk` permission, has no button. Its name is always "Hold to talk". It talks while held, by the pointer (captured, so a drag off the button still ends at the release), by a finger (no scroll, selection or long-press menu) or by Space held while it has the focus. Held, it is filled in `--color-accent-fill` with its glyph in `--color-text-on-accent`, and a `--size-slider-track` level meter runs along its foot, `--space-1` in from the edges. Letting go, the focus leaving it, the window losing focus, the page going out of sight or the view going away ends the talk and stops every microphone track. While it is held, the camera's own sound in this tab is ducked, and it comes back as it was at the release. Why a talk could not start or ended by itself is the button's tooltip and description, as the speaker's reasons are, and is said aloud: "The browser did not allow the microphone.", "Talking needs the box's secure address.", "Someone else is talking on this camera." (4009), "This camera cannot play your voice." (4004) and "The camera stopped taking your voice." (4010). The next press clears it.
- **A bar menu that lists named items, like Presets** (`StageMenuButton` with `menuClassName`, on `ListMenu`), has the menu sizing: rows `--size-menu-item` (40 px) high, `--space-3` (12 px) at the sides and between a label and its check, at least `--size-menu-min` (192 px) wide and at most 20 rem, on `--color-surface-menu` with `--radius-card` and `--shadow-popover`. On a touch screen a row is `--size-control` + `--space-1` high. A long label is cut with an ellipsis; in a list of commands (the presets) the row keeps its full text as its tooltip. It hangs from the side of its button that has room (`alignToRoom`: its right edge when the button is in the right half of the screen), so it never leaves a phone's screen. Menus of short values (the playback speed and steps) and the open list of a `Select` keep the list menu's denser rows.
- **Presets read slot first, then name**. In the presets window each row leads with the camera's slot (`.ptzPresetSlot`): muted (`--color-text-secondary`), in tabular figures, right-aligned in a column as wide as the longest slot of the list (`--ptz-slot-width`, at most 10ch), `--space-2` before the name; a position Bullseye keeps has no slot and leaves the column empty, and a list with no slots has no column. The slot is read out after the kind ("Camera slot 3"), so the row's name still starts with the preset's name. The Presets menu of the bar does the same with the `ListMenu` option's `lead`. **Adding** a preset to a camera that keeps presets in its own slots (`offer.saveStorage` `camera`) asks **Slot** first, then **Name**: the slot is filled with a suggestion (`suggestSlot`: the lowest free number, or the same prefix and padding as the camera's own slots, such as `Preset002`; empty when the format is unknown, with "Leave empty to let the camera pick a slot."), and nothing is written until Save. A slot the camera already lists is refused at the form ("Slot 3 already holds “Door”. Use Rewrite on it."). After Save the message names the slot the server read back from the camera, never the one typed. **Rewrite** (Lucide `Save`, between Rename and Delete) saves the current view over a preset, after a confirm, in place of delete and create; a preset that something uses lists its uses first, as delete does, with "Rewrite anyway".
- **Calibration is manual only for now**: the guide opens on "Click something easy to recognise in the picture." with no method choice, no "Refine automatically" and no "Try automatic again"; the automatic parts below return when `CalibrationMethodsContext` is switched on.
- **The click-to-move calibration guide** is the presets window (`.ptzPanel`: `--color-surface-raised`, `--radius-card`, `--shadow-panel`), docked at the left of the picture but only as tall as its words, and takes the place of the PTZ controls and the presets while it runs. It says one short step at a time in bold body text (`--font-weight-bold`: the instruction to act on), the axis under it as a hint, what the step came to or the box's words for a failure on its smaller message line (`Status`), and its buttons after them. **It opens on a choice of method**: "How should the turns be measured?", then two stacked choices (`.ptzCalibrationChoices`), each a `Button` with its one line under it as a hint, tied to it by `aria-describedby`: **Automatic** (primary; "Bullseye turns the camera and measures the turn from the video.") and **By hand** ("Click any point, then click it again after each turn."), and Cancel. Nothing is sent to the camera until one is chosen: the session starts on the choice, so opening the guide holds no camera. **Automatic** measures each axis from the picture first: "Turn the camera" waits for the live picture to hold still and reads a frame, turns the camera half the usual turn (about 12% of the picture, well short of where the measurement wraps), waits for the picture to catch up and hold still, and measures the shift (phase correlation, `web/src/video/imageShift.ts`), looked for only around where the turn should have moved the picture (0.4 to 2.5 times as far, the same way, within 6% across), so that a fence or a row of posts gives one peak and not several alike, then finds the patch at the middle of the picture again, which is what it sends: where the old middle went. **Then it measures the axis again, finely, by itself**: a turn sized from the share just measured, so the old middle lands about 27.5% of the picture away, **once each way** (an axis that turns unevenly), and the mean of the two is kept; a way the camera has no room for is skipped, and the other is kept alone. The step line says "Fine measurement, turning right…", then "…left…" (up and down for tilt). Only Cancel is offered meanwhile, and the message line says "Measured automatically.", or "The two directions disagreed (…% and …%). Kept the average, …%." when the two ways differ by more than 25% of their mean, or "The two measurements disagreed (…, then …). Kept the second, the more precise one." when the fine one differs from the first by more than 35%, or "Kept the first measurement: …" with the short reason when the fine one fails (it never asks for clicks a second time). The fine measurement follows a measurement by hand the automatic method fell back to. **When it can't be trusted** (no clear match, too small, too far, moved across the axis or not as the camera turned, a picture that never holds still, or an answer the box refuses, an inverted one included: from the picture that is no verdict) or the picture can't be read, the line says "Couldn't measure it automatically: …" with the short reason, the camera goes back to the start, and **the person measures that axis by hand on any point** (owner: "if auto fails (or bad quality) then manual any point"): the bold step "Click something easy to recognise in the picture." with the reason on the message line under it, then **the turn toward the point**: the primary button turns the camera toward the half of the picture the point is in, so the picture slides the point toward the middle and it stays in view, and **its label names the way**, "Turn the camera left" (right, up, down; the middle counts as the right and the lower half); beside it the secondary **"Turn the other way"**, with its hint under it, "The other way, the point may leave the picture.". Before a point is clicked both are disabled, the primary reading "Turn the camera", their `title` and description saying "Click a point in the picture first". A way the camera has no room for keeps the point and shows the box's words, "The camera is at the end of its turn this way. Turn the other way.". Then "Click the same thing again.", with "I can't find it" (half the turn, the same way) and Cancel. Beside the first step **"Try automatic again"** measures the axis automatically once more; the camera is already back at the start, and the axes measured stay. **By hand** goes straight to the same steps and words for each axis, the usual turn (about a quarter of the picture), and after each axis offers the fine measurement rather than running it: "Your clicks measured …%. Refine it?", with **Refine automatically** (primary, its line under it "A bigger turn, measured by Bullseye from the video.", tied by `aria-describedby`) and **Skip**. The axis line under the step names the way the picture moves ("1 of 2: left and right"), up and down for pan on a camera whose axes are swapped. **The result** gives the two shares with **Done** (primary) and **Calibrate again**, which ends the session (the camera goes back to the start) and shows the choice again in the same guide, its buttons pending until the box has answered; the next run's shares replace the shown ones. No word lies over the picture: the only mark there is **the point mark** on the thing clicked, two thin accent lines (`--color-accent`, 2 px, the click ring's line, with a `--border-width` edge in `--color-scrim`) a `--size-control` square centred on the click (`.ptzCalibrationMark`), in the zoom layer, never taking the pointer; nothing is marked while the picture measures. While it runs the view is held at 1× (`ZoomStore.lock`: no wheel, pinch, keys or zoom buttons), the step is read out (`aria-live`) and the focus moves to the button of each step as it comes.
- **A popup opened from a button never leaves the screen** (of the Help opened from the tray of "⋯" on a phone). Its box is a `Popover` (`web/src/components/Popover.tsx`): placed against its button with Floating UI in a portal (in `<body>`, or in the element in full screen), so no tray, bar or panel clips or narrows it. It takes the side it prefers (`top-end` by default), flips where there is no room, shifts to stay `--space-2` inside the screen, is never wider than the screen less `--space-2` each side (on a phone it may take that whole width, its lines wrapping; on a wide screen it is as wide as its words), and scrolls inside itself when taller than the room on its side. Its button names it in `aria-controls`, and `useDismiss` counts a press or the focus in it as inside the button's popup and inside a tray around the button, so Escape still shuts only the popup and gives the focus back. Render it only while open. The Help (`ShortcutsHelp`) is one. Not yet moved: Zoom, a popup with controls, waits until its Tab order is handled in the portal; the `StageMenuButton` menus (the speed, Presets on a wide bar) place themselves by hand and already stay on the screen; on a phone Presets is a `BottomSheet`. A new popup uses `Popover`, never `position: absolute` from its button.

### Type

The whole UI uses two sizes and two weights.

| Role | Size | Weight | Line height | Colour | Measured from |
|---|---|---|---|---|---|
| Page title (text in the title input, title pill) | 14 px | 400 | 20 px | primary | Shot 1 title: cap height 9.5 raw px (10.1 CSS), x-height 6.6 raw px; shot 10 pill |
| Section title (card header, modal title, toast title) | 14 px | 700 | 20 px | primary | Shot 1 "Trigger", shot 6 title, shot 10 toast |
| Table header | 14 px | 700 | 32 px row | secondary | Shot 2, header row |
| Table cell | 14 px | 400 | 32 px row | secondary; primary in the selected row | Shot 2 |
| Body, checkbox and radio label, tile caption | 14 px | 400 | 20 px | secondary | Shot 1 |
| Field label, helper text, breadcrumb, axis text | 12 px | 400 | 16 px (breadcrumb 20 px) | tertiary; breadcrumb secondary | Shot 1 "Receivers", "Match Confidence" (cap height 8 raw px); shot 6 "Username" |
| Group title in the filter sidebar | 12 px | 700 | 16 px | secondary | Shot 5 "Event Type" (55 raw px wide) |
| Button | 14 px | 400 | 20 px | white on primary; secondary; tertiary on ghost | Shot 1 "Create", shot 6 |
| Badge | 12 px | 700 | 16 px | white on accent; accent on accent-subtle | Shot 1 "Labs", shot 4 "New" |
| Link | 14 px (12 px in meta blocks) | 400 | 20 px | accent | Shot 1 "Select All", "Add Action"; shot 8 |

Letter spacing: the reference shows none. `--font-tracking: -0.2px` exists only because Lato is about 3 % wider than the reference face (see Fonts); with a different face set it to 0.

## Layout

| Item | Value | Raw measurement | Shot and region |
|---|---|---|---|
| Top bar height | 50 px | 47, 47, 48 | 1 (y 1..47), 4, 9 |
| Top bar fill | `#f4f4f7` | | 1, 2, 3, 8, 10 |
| Top bar, site selector | 159 px wide, 16 px side padding, 12 px text, 16 px icons, 1 px separator on the right | 149 | 1, x 0..149 |
| Top bar, app cells | 44 px wide; the active cell is white, full height, with a 20 px icon, 4 px gap and a 14 px accent label, 12 px side padding | 41.2 per cell; active 83 | 1, x 150..377 |
| Top bar, right group | 20 px icon and 24 px round avatar, 16 px apart, 16 px from the edge | avatar 25 | 1, x 1280..1340 |
| Icon rail width | 50 px (49 + 1 px right border) | 47 | 1, 5, 9 |
| Rail icon | 24 px box, about 20 px ink | 17 to 20 | 2, x 11..29 |
| Rail item pitch | 44 px (40 px item + 4 px gap), 12 px top padding | 41.1 | 2, y 118..241 and 606..730 |
| Rail active state | Icon in the accent colour; no background, no indicator bar | | 2 (third icon), 8 (gear) |
| Rail groups | Main items at the top, settings group at the bottom | | all |
| Page padding | 16 px | 15, 14.5, 14.5 | 1, 2, 5 |
| Gap between cards | 8 px | 8 | 1 (x 482..490), 5 |
| Rule builder | Three equal columns (flex 1), 8 px gutters, 16 px page padding. 446 px each in a 1437 px viewport | 420 each | 1, x 62..1337 |
| Breadcrumb row | 16 px above, 20 px line, 16 px below | text centre 25.5 below the bar | 1 |
| Filter sidebar width | 244 px, 16 px to the grid | 229.5 | 5, x 67..296 |
| Settings navigation width | 220 px incl. 1 px right border, 8 px side padding | 206 | 8, x 44..250 |
| Form label column | 256 px; rows 32 px with 16 px between | 240; pitch 45 | 8 |
| Content right edge in table views | In shots 2 and 3 the row lines and the toolbar stop about 88 px before the frame edge, but the selected-row fill runs to the edge. The specimen fixes the table at 1282 px. For Bullseye use the 16 px page padding on the right | lines end at x 1265 | 2, 3 |

## Components

All values are CSS px. "Raw" is the screenshot measurement. States not listed (hover, focus, pressed, error) are not visible in the screenshots; see the table of estimates.

### Card / container (`.card`, `.panel`)

- White, 1 px `#eeeeee` border, radius 4 px, no shadow. Shot 1, x 62..481, y 134..468.
- Padding 16 px measured from the outer edge (raw 15). The compact variant in the filter sidebar has 8 px (shot 5, raw 8).
- Header row: 20 px high, 20 px icon in tertiary grey, 4 px gap, title 14 px bold in primary. 16 px below the header (card top to tiles: raw 48.6 = 51.6 px = 16 + 20 + 16).
- Focused card: border in the accent colour (shot 4, "Fabrics" group).
- Inner panel (the camera list in Scope): same border and radius, 8 px padding (shot 1, x 505..894).

### Table (`.table`)

- Header 32 px, rows 32 px (raw 30.11 over 20 rows, shot 2). No header fill.
- A 1 px `#eeeeee` rule on top of every body row and under the last one. No vertical rules, no zebra.
- Cell padding 0 8 px, text left aligned, vertically centred, single line. Numbers are left aligned too (shot 3).
- Header: 14 px bold, secondary colour. Sortable headers have a 16 px arrow after the label (shot 3).
- Row under the pointer: `#fbfbfb` (shot 3, y 532..561). Selected row: `#e6f0ff`, text in primary (shot 2, y 288..316).
- Status column (first): 24 px wide; a 6 px dot (raw 7.0 incl. blur) whose centre is 14 px from the table edge (raw 12.9).
- Type column: 60 px wide; a 20 px device glyph at 8 px padding (centre raw 41 from the table edge). The product pictures are replaced by grey boxes.
- Text columns: the first one starts 92 px from the table edge (raw 86.4). In shot 2 the Name column is 180 px and the others 169 px each.
- Checkbox column (shot 3): 24 px wide, 16 px box at 4 px padding, before the status column. A checked row box takes the colour of its chart series.
- Status text in cells: success green, danger red (shots 2, 3).

### Buttons (`.btn`)

| Variant | Height | Padding | Radius | Fill | Text | Shot |
|---|---|---|---|---|---|---|
| Primary | 32 (raw 30) | 0 16 | 4 | `#006fff` | 14 px regular, white | 1 "Create" (raw 68.5 wide), 8 |
| Primary, disabled | 32 | 0 16 | 4 | `#cce2ff` | white | 6 "Proceed" |
| Secondary | 32 | 0 16 | 4 | `--color-surface-bar` with an inset `--border-width` edge in `--color-border-control` | primary | 6 "Cancel"; the edge: ("barely visible" on a card, in both themes) |
| Ghost (text) | 32 | 0 16 | 4 | none | tertiary | 8 "Cancel" (raw 23.5 from the primary button to its label = 8 gap + 16 padding) |
| Link with icon | 32 | 0 8 | - | none | accent; 20 px icon, 4 px gap | 3 "Sensor Settings", "Create Alarm" |
| Text link | - | - | - | none | accent, 14 px | 1 "Select All", "Add Action" |

Buttons in a modal share the width equally with an 8 px gap (shot 6, raw 137 each).

A secondary button always shows its edge (an inset `box-shadow`, so it adds no size): its fill alone is nearly the card's colour in both themes.

### Text input and search field (`.input`)

- Height 32 (raw 30), radius 4, fill `#f6f6f6`, no border, 8 px side padding, text 14 px in primary. Shots 1 (title), 2 and 3 (search), 6, 8.
- Search: 20 px magnifier icon in tertiary at the left, 8 px gap, placeholder "Search" in `#bdbdc0`. Width 248 px in shots 1, 2 and 3 (raw 232 to 233).
- Outline variant: white with a 1 px `#eeeeee` border (shot 1 "no helmet" with a clear icon 18 px from the right edge; shot 5 "Find anything...").
- Field label above: 12 px tertiary, 16 px line, 6 px above the input (shot 6); 4 px in the compact variant (shot 1 "Receivers").
- Password field: 20 px eye icon at the right (shot 6).

### Select (`.select`)

- Height 32, radius 4, white with a 1 px border, 8 px padding, 16 px chevron at the right, text secondary (shot 1 "Select Tag", raw 134 wide).
- Filled variant: `#f6f6f6`, no border, text primary (shot 5 "Cameras"). The open list is not visible in any screenshot.

### Checkbox (`.check`)

- 16 px box (raw 15.06), radius 4, 1 px `#c0c0c0` border, white.
- Checked: fill and border `#006fff`, white tick with a stroke of about 1.5 px.
- Label 14 px secondary, 8 px from the box (raw 8).
- Lists: 28 px pitch (16 px box rows with 12 px gaps; shot 1, raw 26.31). Dense lists: 24 px pitch (shots 4, 5, 11, raw 22.58).

### Radio button (`.radio`)

- 16 px circle (ring centres 14.5 raw apart + border), 1 px `#c0c0c0` border, white.
- Selected: 1 px accent ring and a 6 px accent dot (raw 5.5). Shots 1, 8.
- Label 8 px from the ring; 16 px between options.

### Segmented control and tab strip

- **Outline (`.segmented`)**: 1D / 1W / 1M and Temperature / Humidity / Light, shot 3. Height 32 (raw 30), 1 px `#eeeeee` border, radius 4, white. Items have 8 px side padding and are separated by a 1 px divider 16 px high; the container has 4 px side padding. Idle text tertiary, selected text accent, no fill on the selected item. A 16 px icon can be an item (calendar). In the filter sidebar the items share the width (shot 5).
- **Track (`.segmented-track`)**: Always / Predefined / Custom, shot 8. Track 32 high (raw 30.5), fill `#f4f4f7`, radius 4, 2 px padding. Items 28 high with 16 px side padding, text secondary. The selected item is a white pill, radius 4, text accent.
- **Icon tabs (`.icon-tabs`)**: shot 5. Same track with five equal icon items.

### Tile tabs (`.tile`)

- Shot 1, Trigger and Action cards. Six equal tiles in a row, 8 px gap (raw 7.5), height 64 (raw 60), 1 px `#eeeeee` border, radius 4, white.
- Content centred: 20 px icon in tertiary, 4 px gap, caption 14 px secondary (12 px in the Action card). Icon centre 20 px and caption centre 44 px below the tile top (raw 18.5 and 41.5).
- Selected: border and icon in the accent colour; caption unchanged; no fill.

### Slider (`.slider`)

- Shot 1 "Match Confidence". Track 4 px high (raw 3.6), fully rounded; filled part `#006fff`, rest `#eeeeee`. Track 336 px long in the reference (raw 315).
- Thumb 16 px circle (raw 14.5), white with a light border.
- Above it a 12 px tertiary label on the left and the value on the right.

### Badge (`.badge`)

- "Labs", shot 1: height 20 (raw 19.5), radius 4, fill accent, white 12 px bold text, 12 px icon, 4 px padding and gap (raw 47 wide).
- "New", shot 4: height 16 (raw 14.5), fill `#e6f0ff`, accent 12 px bold text.

### Chip with remove (`.chip`, `.chip-field`)

- Shot 1 "Receivers". Chip 24 high (raw 22), radius 4, fill `#f2f2f2`, text 14 px secondary. A 20 px avatar (raw 19) at 2 px from the left, 4 px gap, name, remove icon.
- The field around it: 32 high, 1 px border, radius 4, chips inset 4 px.

### Modal (`.modal`, `.scrim`)

- Shot 6. Width 340 (raw 320), radius 4 (fits 4.25 to 5.0), white, padding 20 on every side (raw 19.5, 18).
- Title bar: one 20 px line, centred 14 px bold title in primary; a 16 px close icon in tertiary at the top right, inside the padding. No divider under the title.
- Body in the reference: picture 32 px below the title, caption 14 px centred 24 px below the picture, 12 px sub-caption, 12 px paragraph with an inline accent link, then the fields.
- Button row: 20 px above, two equal buttons, 8 px gap, secondary left, primary right.
- Scrim: black at 64 %, over the whole viewport including the top bar and rail.

### Toast (`.toast`)

- Shot 10, bottom right corner. Width 360 (raw 342), radius 4, soft shadow.
- Title bar 40 high (raw 38), fill `#eef0f2`, 14 px bold primary, 12 px side padding.
- Row 44 high (raw 42), white: 20 px file icon, text secondary, a 20 px success-green check circle at the right.

### Thumbnail card (`.thumb`)

- Shot 5. Square, radius 4, six per row with 8 px gaps (raw 166.5 each, gap 7.5); the size follows the width.
- Top left overlay at 4 px inset: a dark translucent block, radius 4, padding 4, two 12 px lines in white (camera name bold, date regular); raw 37 high.
- Bottom left and bottom right, 4 px inset: 24 px badges (raw 23), same dark translucent fill, radius 4; a 16 px white icon or 12 px white text ("90%").
- Shot 9 shows the wider event card: image on top, then a 14 px bold line and a 12 px tertiary line under it, duration right aligned.

### List row with a trailing count (`.count-row`)

- Shot 7 "Users" card. Row pitch 28 (raw 26.3), label 14 px secondary, count right aligned in tertiary, optionally followed by a 16 px accent icon. Card header: 14 px bold title with a 20 px chevron at the right.
- Shot 1 Scope list: the count sits at the right in placeholder grey after a 16 px zone icon.

### Breadcrumb (`.breadcrumb`)

- Shot 1. 12 px text, 20 px line. Parent in the accent colour, a 12 px chevron in tertiary, current page in secondary; 8 px gaps (raw: 74 px link, separator at 144..146, text from 155).

### Status dot (`.dot`)

- 6 px circle. Green `#3bcc66` (online), red `#f03c3e`, amber `#f5a623`. Shots 2, 3, 4, 10.

### Skeleton (`.skeleton`, `Skeleton`, `SkeletonGroup`)

"Can skeletons be done for it? Skeletons should be in the design system too." A skeleton stands where event data is on its way, in the shape of what will come, so the screen does not jump when it comes. Not measured from references (the reference shows no loading states).

- **A bone** (`Skeleton`, in `web/src/components/Skeleton.tsx`) is a block in `--color-skeleton` with `--radius-control`. A lighter band in `--color-skeleton-sheen` sweeps across it from left to right every `--motion-skeleton`. The shapes:
  - `line` stands for a line of text. It is as tall as 14 px type (`--font-size-md`), centred on its 20 px line, and as wide as it is given.
  - `block` stands for a picture or a box, at the size it is given.
  - `round` stands for a pill or a dot, with `--radius-round`.
- **Neutral, never the accent.** A skeleton can't be taken for footage, a mark or a selection. The time scroller's coverage skeleton follows the same rule.
- **Reduced motion:** under `prefers-reduced-motion` a bone is a still block in `--color-skeleton`, with no sweep.
- **A group** (`SkeletonGroup`) holds the bones of one place: a table, a list, a grid of cards. It is `aria-busy`, its bones are hidden from screen readers, and a polite status says what is loading ("Loading events…", "Searching…"). The words a screen used to show while loading move into that status.
- **Laid out as the content.** The bones sit in the rows, cards or lanes of what will come, at their sizes, and about a screen's worth of them (8 rows or cards):
  - The Logs table and its phone cards.
  - The Search results, as rows or as cards depending on the view.
  - A result's picture (`StillImage`): the whole 16:9 slot is a skeleton while its picture is on its way. A slot with no picture to show (no recording, busy, failed) shows the camera and the time instead.
  - The timeline's marks: a lane `--size-mark-pill-width` wide (`--size-mark-pill` high on a scale on its side), in the marks' place, over the part of the view whose events have not come yet.
  - Only the first load of a list is a skeleton. A new search keeps the last results dimmed and busy, and "Load more" says so on its button.
- **Not after a failure.** A failed load shows its error and Try again, never a skeleton that waits for ever.

### On screen first (Search › Events)



- **Pictures.** Every result's picture is asked for, and none is cancelled by scrolling:
  - first those whose picture shows on the screen, from the top of the screen down;
  - then the rest, from the top of the list down, at most `STILLS_IN_FLIGHT` (3) at a time.
  - Scrolling only changes a picture's turn.
  - At most `STILLS_AHEAD` (100) pictures off the screen are fetched ahead of being looked at, so they never push what was just seen out of the 200 the browser keeps (`STILL_URLS_KEPT`).
  - A request stops only when its result leaves the page, for example after a new search.
- **Drawing.** A result far off the screen is not laid out or painted until it nears it (`content-visibility: auto`), and holds about a result's height meanwhile: 80 px for a row, 140 px for a card.
  - A result under the pointer, with the focus or its menu, or just arrived is always drawn in full, so its grown picture or menu is never clipped.
  - Pictures decode off the main thread (`decoding="async"`).

### Timeline list (`.timeline`)

- Shot 10. A date line in 14 px tertiary. Each entry: time in 14 px bold primary, right aligned in a left column; a 1 px vertical line in a light accent tint; camera name in 14 px bold primary; below it a 212 x 120 thumbnail (raw 200 x 113), radius 4, and 8 px to its right a note box.
- Note box (`.note`): fill `#f6f6f6`, radius 4, 12 px padding, 44 px minimum height (raw 42), 14 px primary text.
- Under the time: a 12 px tertiary duration ("24s") or a small camera icon.
- Case title: a pill (`.pill`) 32 high, fill `#f4f4f7`, radius 4, with a status dot and the name.

### Clip bar (`ClipBar`, `web/src/screens/timeline/clipBar.module.css`)

- On a phone held upright the clip bar takes the control bar's place with its own two rows: the times, then the length and the actions in 44 px targets. It is taller than the one-row control bar, so it rises over the bottom of the picture.
- Stacked, the second row never wraps, so the bar keeps its height whatever its words say: the actions sit `--space-3` inside their edges (not `--space-4`) and keep their words, and the length gives way first, cut with an ellipsis.
- On a phone held upright a clip handle's grip (its time with seconds) starts at the standing scale's edge, with no inset, so it ends before the coverage bar.

### Chart (`.chart`)

- Shot 3. No frame. Horizontal grid lines every 32.5 px (raw 30.6) and vertical ones every 49.6 px (raw 46.7), 1 px `#eeeeee`.
- Axis text 12 px tertiary: y values right aligned 8 px left of the plot, x labels centred under the vertical lines.
- Series: lines of about 1.25 px (estimate), no markers, no fill, in the series colours. The checkbox of each plotted row has the colour of its line.

### Map pins and clusters (`.map-cluster`, `.map-label`)

- Shots 4, 11. Cluster: 32 px circle (raw 30), fill `#52565b`, white 14 px bold count.
- Site label: 28 high (raw 26), radius 4, fill `#2b2c2d`, white 14 px text, then a 6 px status dot and a count; 8 px padding and gaps.
- Map base: light grey `#f5f7f9`. The map tiles themselves are not specified.

### Settings navigation (`.nav`)

- Shot 8. Items 32 high (raw 30), radius 4, 8 px padding, 20 px icon, 8 px gap, 14 px primary text. Selected: fill `#f4f4f7`, icon and text accent.
- Groups separated by a 1 px divider with 8 px above and below. A 12 px tertiary version line and 12 px accent links at the end.
- Superseded for the settings area by the settings design: `SettingsMenu` (40 px items, 12 px padding, the card radius, 248 px column); see "Settings area (Task 42)". `.nav` stays for the first design's views.

## Dark theme (Task 42)

The dark theme is the main design; light matches it. Both themes come from `tokens.css`: the `:root` block is light, and the same names get dark values in a `prefers-color-scheme: dark` block (unless `<html data-theme="light">`) and in `:root[data-theme="dark"]`. The two dark blocks hold the same values. The web app sets `data-theme` from the person's choice (top bar switch, Settings › General: follow the system, light or dark), kept in this browser only.

A project decision holds in both themes: dots, icons, fills and borders keep the reference colours (`--color-accent #006fff`, the status colours, the series); small text uses text variants that pass 4.5:1.

| Token | Light | Dark | Contrast of text (dark) |
|---|---|---|---|
| `--color-surface-page` | `#ffffff` | `#131416` | |
| `--color-surface-bar` | `#f4f4f7` | `#1c1e21` | |
| `--color-surface-control` | `#f6f6f6` | `#212327` | |
| `--color-surface-raised` (new: setting group, side panel content, popover) | `#ffffff` | `#18191c` | |
| `--color-surface-menu` (new) | `#ffffff` | `#161719` | |
| `--color-surface-pill` (new: selected pill and capsule tab) | `#ffffff` | `#33363b` | |
| `--color-surface-chip` | `#f2f2f2` | `#2a2c30` | |
| `--color-surface-selected` | `#e6f0ff` | `#13253d` | |
| `--color-border` | `#eeeeee` | `#2a2c30` | |
| `--color-border-control` | `#c0c0c0` | `#4a4d52` | |
| `--color-text-primary` | `#212327` | `#e8e9eb` | 15.2 on page, 13.8 on bar |
| `--color-text-secondary` | `#50545a` | `#c2c4c8` | 10.6 on page |
| `--color-text-tertiary` (icons) | `#808388` | `#8e9196` | 5.8 on page |
| `--color-text-tertiary-small` | `#686b70` | `#9a9da2` | 6.8 on page, 5.8 on control |
| `--color-text-accent` (new: links, selected text) | `#0062e0` (5.5 on white, 5.0 on bar, 4.8 on the accent tint) | `#5ea3ff` | 7.2 on page, 4.7 on the pill |
| `--color-text-success` / `-warning` / `-danger` | `#2a7a3f` / `#946000` / `#c42b2d` | `#4fd17a` / `#f5b13d` / `#ff6b6b` | 9.4 / 9.9 / 6.6 on page |
| `--color-danger-fill` (new: destructive confirm button) | `#c42b2d` | `#c42b2d` | white text 5.6 |
| `--color-surface-warning`, `--color-surface-danger` (new: callouts) | `#fff4e0`, `#fdecec` | `#33270f`, `#3a1a1b` | |
| `--color-surface-offline` (new: a timeline band where Bullseye or a camera was offline; quieter than the footage and the marks) | `#e9ebee` (primary text 13.2) | `#3a3d42` (1.7:1 on the dark page) | primary text 8.9 |
| `--color-usage-*` (new: usage bar) | recordings = series 1; free `#d9dbde`; beyond `#eeeff1`; marker `#212327` | free `#3a3d42`; beyond `#2c2f33`; marker `#e8e9eb` | |
| `--color-skeleton`, `--color-skeleton-sheen` (new: Skeleton) | `#eeeeee`, `#f8f8f8` | `#26282c`, `#313338` | |

The accent `#006fff` passes only 4.45:1 as text on white and 4.1:1 on the dark page, so links and the text of selected items moved to `--color-text-accent`; the accent stays for fills (primary button, checked boxes, switches), icons and the focus ring (`#4d9bff` in dark). The ratios were computed with the WCAG formula.

## Settings area (Task 42)

The patterns are written out in the UI pattern notes (not published), sections 2 to 5 and 9. Our own components, tokens and icons; nothing of the reference product's markup, CSS, fonts, icons or images. The React components are in `web/src/components`; `components.css` has the same rules as plain classes for the specimen (view i), and the in-app gallery shows them at `#/gallery/settings`.

New tokens: `--size-settings-menu 248`, `--size-settings-label 300`, `--size-settings-content 880`, `--size-setting-row 48` (a 32 px control and 8 px above and below), `--size-menu-item 40`, `--size-side-panel 400`, `--size-switch-width 36` / `--size-switch-height 20`, `--size-usage-bar 8`, `--size-severity-segment 8`, `--size-tooltip 280`, `--radius-card 8` (setting groups, capsule tracks, callouts, tooltips; controls and the older cards keep 4), `--font-size-lg 16` / `--line-height-lg 24` (section and panel titles), `--shadow-panel`, `--shadow-popover`.

| Component (`web/src/components`) | API | Pattern |
|---|---|---|
| `SettingsLayout`, `SettingsMenu` | `SettingsMenu({label, groups: SettingsMenuItem[][], activeId, footer})`; `SettingsLayout({menu, title, tabs, phoneView: 'menu' \| 'content', backHref, children})` | Menu column with icons, groups split by a divider, the current item on the bar fill in the accent text, version and links at its foot; content column with a title and an optional tab bar. Below 768 px the menu is a page of its own with chevrons, and the content has "All settings" back |
| `Tabs`, `TabPanel` | `Tabs({label, tabs: {value,label,icon?}[], value, onChange, idBase, variant: 'capsule' \| 'icons'})` | Capsule tab bar (40 px track, raised pill) and the side panel's equal-width icon tabs. A real tab list: one tab stop, arrows, Home and End |
| `SettingRow` | `SettingRow({label, info?, badge?, reset?, labelFor: 'field' \| 'group', note?, description?, error?, marked?, path?, wide?, children: node \| (ids) => node})`; the ids are `controlId`, `labelId`, `noteId`, `errorId`, `describedBy`, `invalid`; `CompactRows` context | Label column of 300 px with the (i) tip; the control centred in a 32 px line on the label's line; under it the row's error and a visible note only when there is something to say. `description` is read out with the control but not shown. `marked` puts an accent dot before the label (a camera's override). Compact in a side panel (`CompactRows`) and below 1024 px: label left, control at the right end of the line; when it does not fit, label on top and control under it; `wide` puts a slider, a table or a list of radios under the label |
| `SettingGroup`, `SettingSubheading`, `SettingSource` | `SettingGroup({title?, info?, description?, action?, variant: 'card' \| 'plain'})`; `SettingSubheading({children, info?})`; `SettingSource({text, onReset?, resetLabel?, resetText?})` | Rounded raised card with a bold heading and text links at its right, or a plain list (General, as in the reference's general page); a bold "Advanced" splits a list; "Default" / "Set here" / "Inherits: 30 days" / "Set for this camera" with a reset link |
| `InfoTip` | `InfoTip({about, children, placement?, align?, badge?, buttonLabel?})` | The (i): a button named "More about …" whose description is the tip; the tip opens on hover and focus, closes on Escape (which goes no further), and may hold several paragraphs. Built on Floating UI (`@floating-ui/react`): open, it is drawn at the page's top level (a portal in `<body>`, `position: fixed`, above every layer), so no panel that clips or scrolls can cut it; `placement` (`top` by default, or `bottom`) is only the side it prefers: it flips where there is no room, shifts to stay 16 px inside the screen, follows a scroll or a resize, and a tip taller than the room scrolls inside. `align="start"` lines it up with the button's left edge |
| `Switch` | `Switch({label, hideLabel?, labelPlacement?, after?, checked, onChange})` | Pill switch, role `switch`; `after` holds an (i) outside its name; `labelPlacement="start"` puts the label and its (i) on the left and the switch at the right end of the line |
| `NumberField` | `NumberField({label, hideLabel?, externalLabel?, value: string, onChange(text), unit?, min?, max?, step?, error?, describedBy?})` | Number with its unit inside the field and up/down steppers (out of the Tab order; the arrow keys step the spinbutton); 160 px wide unless a caller sets `--number-field-width` |
| `Select` (extended) | `leadingIcon` | Select with a caption label above and a magnifier inside |
| `Slider` (extended) | `layout: 'stacked' \| 'inline'` | Slider with the value at the right of the track |
| `ChipInput` | `ChipInput({label, values, onChange, placeholder?})` | Chips in a field; Enter or comma adds, Backspace removes the last |
| `Callout` | `Callout({tone: 'info' \| 'warning' \| 'danger', children, action?})` | Soft box with an icon, a sentence and an inline link |
| `UsageBar` | `UsageBar({label, segments: {key,label,value,color,hatched?,detail?}[], marker?, format})` | Segmented bar, legend of dots and figures, and a popover on hover or focus; the bar is a button whose name holds the breakdown. A segment's `detail` is a line under its row in the popover, tight under it and `--space-row` from the next row. A deleted camera's footage reads "Bakery (deleted)", its name when it was deleted, or its id when that was not kept |
| `SidePanel`, `KeyValueList` | `SidePanel({title, onClose, mode: 'docked' \| 'modal', dirty?, tabs?, tab?, onTabChange?, footer?})`; `KeyValueList({items})` | 400 px panel at the right under the top bar: centred title (it takes the focus on open), close, icon tabs, scrolling content, footer. `docked` (default): a named complementary region beside the page, which stays usable and narrows; Escape inside it closes it. `modal` (phones, create forms): a scrim, an inert page, a focus trap, a press beside it closes it. With `dirty`, closing asks "Discard changes to …?" first |
| `Card` (extended) | `status?`, `href?` | A header with a status mark after the title, and a title that links to the card's page with a chevron ("Recent detections >"), for Task 44 |
| `Collapsible` | `Collapsible({title, description? (a state, never help), defaultOpen?, variant: 'section' \| 'card'})` | Section or card with a chevron ("Advanced", "How it works") |
| `CheckboxTree` | `CheckboxTree({label, items, checked: Set, onChange})` | Nested checkboxes: a child only under its checked parent; the parent shows the mixed state |
| `CheckboxTree` (extended: columns) | `CheckboxTree({…, heading?: {label, tip?}, columns?: {key, label, tip?, checked: Set, onChange, invalid?, data?}[]})`; item `data?` | Further columns of boxes at the right of every row, each under a short header with its (i) (the tree's own boxes get `heading`). A column's leaf box is its own id; a parent's box is derived (ticked when all its children are, mixed when some are) and ticks or clears them all. Boxes take the tree's row size (`--size-list-row`, 28 px), in 44 px targets on touch; the fold chevron keeps its place on every row so the columns line up, and labels wrap, so two columns fit a 360 px phone. Kinds of one group are `--space-row` apart and the groups `--space-group` (Grouping and spacing). Without `columns` the tree is as before. Used by the Event types (Detect / Alert) of Recording and the camera panel |
| `CameraFilterGroup` (in `FilterColumn.tsx`; logic in `cameraTree.ts`) | `CameraFilterGroup({cameras: {id, name, count?}[], chosen: string[], none?, onChange: ({chosen, none}) => void})` | The Cameras group of a filter column, built on `CheckboxTree` as the event types are: the camera search and one parent row "All cameras" (with the total when the cameras show counts: "All cameras (12)") over the indented cameras, with a fold chevron. Ticked is shown: with no filter (`chosen` empty, `none` false) every camera is ticked; `none` is every camera cleared, which shows none. The parent is clear with none ticked, mixed with some, ticked with all; its click ticks them all, or clears them all when all are. All ticked again is no filter. While the search has text the list shows the matching cameras and the ones a filter chose (so each can be cleared; with no filter, only the matching ones), and the parent reads "All matching cameras" and acts on the matching cameras only, leaving a ticked camera that does not match alone. Used by Search and Logs |
| `ZoomSlider` (in `web/src/screens/timeline/ZoomSlider.tsx`) | `ZoomSlider({level, onLevel, onStep})` | The time scroller's zoom between − and +: `role="slider"` with `aria-valuemin`, `aria-valuemax`, `aria-valuenow` and the span as `aria-valuetext` ("1 h on the scale") and a visible label. Drag, a press on the track, the wheel (no Ctrl), the arrows, Page keys, Home and End; the scroller eases the zoom around the playhead. On a scale on its side (the grid's Timeline sheet, a tablet) it takes the middle of the head row, at least 96 px (`4 × --size-chip`); a row of its own under the date and LIVE on an upright phone; hidden in the one-camera view on an upright phone and on a phone held sideways (no room for a finger's track), leaving − and +. The track is inset half a thumb at each end, so the thumb at either end never covers the gap to − or to the span label |
| `Severity` | `Severity({level: 1–4, label?})` | Four short segments in the level's colour; read out as "Severity: Warning, 3 of 4" |
| `ActionLinks`, `StatusText` | `ActionLinks({divided?, label?})`; `StatusText({tone})` | "Create new \| Manage" with a short divider; status in words and colour |
| `ConfirmDialog`, `ConfirmAction` | `ConfirmAction({label, confirmLabel, destructive?, onConfirm, children})` | A text-link action (red when destructive) that asks in a dialog; Cancel has the focus |
| `ThemeToggle` | none | The light/dark switch at the top right |
| `Button` (extended) | `variant: 'link' \| 'linkDanger' \| 'destructive'` | Text-link actions in rows; the red confirm button |
| `Checkbox` (extended) | `after`, `indeterminate` | A checkbox followed by an (i) or a badge, outside its name |
| `StatusDot` (extended) | `tone: 'neutral'` | Grey dot for "nothing there" |
| `useFocusTrap` | `useFocusTrap(layer, container, {onEscape, initialFocus})` | The modal's trap, shared with the side panel; layers stack, so Escape closes only the innermost |

Every control (`Switch`, `RadioGroup`, `SegmentedControl`, `Checkbox`, `Select`, `ChipInput`, `NumberField`) takes `invalid` and `describedBy`, so a row's error and note reach whatever it holds. `InfoTip` opens on hover, focus and a click or tap (which toggles it); the open tip takes the pointer, a bridge covers the 8 px gap and it closes 200 ms after the pointer leaves (WCAG 1.4.13); closed it is not displayed, so it takes no room, and stays beside its button as the description. **A tip's width is its own, never its container's** (tips "inherit width of their container"): up to `--size-tooltip` (280 px) and never wider than the screen less 16 px each side, whatever column or panel holds the (i). A new popover that must leave a clipping panel is placed the same way, with Floating UI in a portal, not by hand from `getBoundingClientRect`.

Rules for the settings screens (fix round 1, after the design review):

- **Save model.** One sticky save bar per settings layer, shown only while something is unsaved: "N unsaved changes", a text-link Discard and the primary Save, starting at the control column. Save sends every edited setting of the layer with the revision, whatever section it is on. A refusal of a row on another page is listed in the bar as a link that goes there and focuses the field; a refused control of any kind is marked and takes the focus; a closed Advanced section with a refused row opens. In the camera panel the footer is the same bar. Leaving the settings area, closing a camera panel with edits, or choosing another camera asks first ("Discard changes?", Cancel focused).
- **Captions.** Nothing visible for a default (global) or an inherited value (camera); it is read out with the control ("Default value.", "Follows the global setting: 30 days."). The reset is a small rotate-ccw icon button (`reset={{text, onReset}}`) on the label line, after the (i) tip, with a 44 px touch target and no change to the row's height. Globally it shows only when the value differs from the built-in default ("Reset to default: 30 days"); on a camera it shows whenever the camera has its own value, even one equal to the global value ("Use the global value: 30 days"), with an accent mark by the label and one summary line at the top of the panel's settings ("Rows without a note follow the global settings; N set for this camera."). Rows are back to 48 px.
- **Reset** is an edit like any other: the field shows what it returns to, the bar counts it, and Save sends `inherit`. The default in the link comes from `web/src/api/settingDefaults.ts`, a hand copy of the server's `BuiltInDefaults` that the mock also reads.
- **A row's explanation is behind its (i), never text under the control**. That holds for a row whose control is a button, such as PTZ "Calibration": a `SettingRow` with `info` and `labelFor="group"`, the button as its control. `note` is for a short live value or a refusal, not for help text.
- **Not yet available** choices are shown disabled with an (i) saying when they come (Recording mode "Events only", decision D24).
- A choice that reveals rows (Recording mode → hold window; the high/low quality switch → high-quality days; Event footage "Its own number of days" → event days; Space limit "Fixed size" → size in GB) renders the dependent rows right under it.
- A choice that reveals rows (Recording mode → hold window; the high/low quality switch → high-quality days; Event footage "Its own number of days" → event days; Space limit "Fixed size" → size in GB) renders the dependent rows right under it.
- Only settings the server lists for the scope get a row.
- Destructive text-link actions confirm in a dialog.
- Coloured words only where the colour carries meaning; always the word as well.

Tightened in this task (visible elsewhere): the secondary button has the bar fill and primary text (it was nearly white on white); link and selected text use `--color-text-accent`; cards, modals, toasts and tiles sit on `--color-surface-raised`; the selected pill of a segmented track uses `--color-surface-pill`; radio rows wrap; the slider thumb is white in both themes.

**Labs badge contrast (M1).** The badge is white 12 px bold on the reference accent `#006fff`: 4.45:1, 0.05 under the 4.5:1 that a project decision asks of small text. A project decision keeps the reference fill, and making the text count as large needs 18.66 px bold, which the 16 px badge cannot hold; so the badge stays as the reference draws it, and this is recorded as a known shortfall for the owner. The primary button has the same pair at 14 px. The subtle badge (`--color-accent-subtle` with `--color-text-accent`) passes and is the alternative if the owner prefers it.

New tokens in fix round 1: `--color-surface-menu-active` (`#f4f4f7` / `#232528`: the settings menu's current item, accent text 6.0:1 on it in dark) and `--color-text-on-accent-disabled` (`#ffffff` / `#8e9196`: a disabled primary button in dark no longer looks enabled).

Not built: the date-range popover with quick ranges (not cheap enough for this task); the weekly schedule editor; the notification matrix (no server yet); the "How it works" flow diagram as a component (the collapsible card is there to hold one).

## Devices (Task 43)

Patterns from `ui-patterns-reference.md` sections 4, 5 and 9 ("Devices with filters"). No new tokens: the filter column uses `--size-filter-sidebar` (244) and `--size-list-row-dense` (24), the panel `--size-side-panel` (400).

| Component | API | Pattern |
|---|---|---|
| `FilterColumn`, `FilterGroup` (`web/src/components/FilterColumn.tsx`) | `FilterColumn({label, open, onOpenChange, top?, activeCount?, footer?, children})`; `FilterGroup({title, options: {value,label,count,checked}[], onToggle(value), empty?, defaultOpen?})` | The collapsible filter column at the left of a list: a region named by `label` with a "Filters" heading and a fold toggle (`aria-expanded`; folded it is a 48 px strip with a badge of the filters set, and on a phone a "Filters" bar above the list). `top` holds the search and the list \| grid switch at the column's full width. Each group is a `Collapsible` heading (h3) over 24 px checkbox rows named "Online (8)", the count in tertiary text. For Detections and Logs later as well |
| `Readings`, `SoftLink` (`web/src/components/Readings.tsx`) | `Readings({label, items: {key, icon?, text, tone?}[]})`; `SoftLink({href, icon?, children})` | The side panel overview's row of reading chips (24 px capsules, a 16 px glyph, status tones only where they mean something) and its full-width soft action (32 px, bar fill, accent text: "View recordings") |
| `Table` (changed) | column `fullHeader?` | Body rows are memoised: a row is drawn again only when its row object, its selection or the columns change. The rows get one stable select function that calls the latest `selection.onSelect`. A screen that refreshes keeps unchanged objects (`reconcile` in `screens/devices/deviceFilters.ts`) and memoises its columns; in development a table whose columns are new (same keys) on three renders in a row logs an error once. `fullHeader` gives a short header its full words for assistive technology ("Resolution" / "Recording resolution"). Only the sorted column shows its arrow; another shows it under the pointer or the focus |
| `CameraPanel` (`web/src/screens/settings/CameraPanel.tsx`) | `CameraPanel({device, names, global, modal, onClose, onSaved, onDirty, overview})` | The one camera panel: the Overview tab is what the page passes (Settings › Cameras: the facts; Devices: picture, readings, facts and actions); the Settings tab is the camera's overrides with its save bar, as Task 42 built it |
| `StreamLoginFields` (`web/src/screens/CameraLoginFields.tsx`) | `StreamLoginFields({value, onChange(field, text), errors, mainInput, subInput, userInput, password, passwordGone, onPasswordInput})` | The wizard's "Add by stream address" fields (main and sub address, user name, password kept in its input only), shared by the wizard and "Replace login" |
| `LiveTile` (extended) | `linkTitle?`, `held?`, `showName?` | The tooltip of the name link (the grid's names open the panel: "Details of Gate"). `held`: another view plays this camera, so the tile lets go of its stream and its place in the grid and says "Shown in the panel". `showName={false}`: the name is read out only (the panel's title already names the camera) |

Rules for the Devices screen:

- **Table.** 32 px rows: status dot, type glyph, name (the row's button), status word in colour (a key glyph and "needs its login" for a camera whose login cannot be opened), model, address, last event as a relative time, recording mode, resolution in megapixels of the main stream, rounded as cameras are sold (2MP, 4MP, 8MP; one decimal under half a megapixel, 0.3MP; "–" until measured; the header reads "Recording resolution" to a screen reader). A camera without events shows "–", read as "No events yet". Every text column sorts; without a chosen column the list is by name, A to Z, and the Name header shows it. The table never squeezes Name under 140 px: beside a docked panel the last-event and resolution columns give way; on a phone it keeps dot, name and status; otherwise its box scrolls sideways.
- **Small text** (counts, the camera count, messages, the empty state) uses `--color-text-tertiary-small` (5.35:1 in light); `--color-text-tertiary` is for icons only.
- The search and the list | grid switch share one row at the top of the filter column.
- **Filters** count within the search and the other groups (a count says what checking the box shows). Within a group values widen the list, between groups they narrow it. The filters, the search, the view, the sort and the open camera are in the address (`#/devices/gate?status=online&model=Dome+2K&model=Bullet+4K&sort=name&dir=desc`: one key per value, encoded once; the default sort is not written); filters change it without a history entry, opening a camera adds one.
- **Panel.** Docked from 1230 px (the list ends before it); below 1426 px opening it folds the filter column, and closing it unfolds the column again unless the person folded or unfolded it meanwhile. Below 1230 px and on a phone it is modal. In the grid, the open camera's card is held ("Shown in the panel", accent outline), so one tile plays it. Another row swaps it; with unsaved settings it asks "Discard changes to Gate?" first. Escape and × return the focus to the row (or the grid's name); after Remove, to the row that took its place.
- **Overview.** The sub stream small (no switch), readings, "View recordings", a danger callout with "Replace login" when health says the login cannot be opened, a warning callout with the recorder's words when it does not run what was asked, the facts (never a login), and the text actions Rename \| Replace login \| Remove camera (red; it confirms and says the footage is kept, D19).
- **Live updates.** The list and health are read every 10 s while the tab shows and on focus; unchanged rows are not drawn again; a status change of the open camera is said in the screen's polite region.

## Fonts and icons

### Typeface: Lato

Candidates were rendered in headless Chrome at the reference scale and measured with the same script as the references.

Width of fifteen strings that occur in the screenshots, as render / reference in raw px, at the size where each font fits best:

| Font | Size | Regular, mean error | Bold | 12 px strings | "192.168.150.150" (ref 86) |
|---|---|---|---|---|---|
| Figtree | 13 | 1.3 % | 1.5 % | 3.0 % | 86 |
| Mulish | 13 | 2.2 % | 1.6 % | 0.8 % | 95 |
| Nunito Sans | 13 | 2.4 % | 2.1 % | 3.5 % | 95 |
| Inter | 13 | 2.9 % | 4.2 % | 3.0 % | 87 |
| Open Sans | 13 | 2.7 % | 4.2 % | 1.2 % | 93 |
| Source Sans 3 | 14 | 3.7 % | 0.7 % | 2.8 % | 88 |
| Lato | 14 | 4.7 % | 2.6 % | 4.3 % | 99 |
| Lato, tracking -0.2 px | 14 | 2.6 % | 0.7 % | 2.0 % | 96 |
| Roboto | 14 | 4.9 % | 3.3 % | 4.2 % | 99 |
| Carlito | 15 | 2.8 % | 1.5 % | 3.6 % | 96 |

Width alone would pick a 13 px font. The vertical metrics decide the size. Rows of ink in "Safety Violation - No Helmet" (shot 1, raw px):

| | Cap height | x-height |
|---|---|---|
| Reference | about 9.6 | about 6.6 |
| Lato 14 | 10 | 7 |
| Lato 13, Figtree 13, Inter 13, Nunito Sans 13 | 9 | 6 |
| Carlito 15 | 10 to 11 | 7 |

The reference text is 14 px with narrow letters. The glyph shapes (single-storey g, straight-tailed y, slanted cut on t, R with a straight leg, flag on 1) match Lato. In an overlay of the specimen on shot 1, identical words ("Trigger", "Person", "Vehicle", "Include", "Objects", "Sensors") coincide to within one pixel. `verification/font-candidates.png` shows the candidates.

Lato differs from the reference face in two ways. It is about 3 % wider, which `--font-tracking: -0.2px` compensates. Its figures are wider: a 15 character IP address is 96 raw px against 86. That is not compensated.

Stack: `"Lato", "Segoe UI", system-ui, -apple-system, "Helvetica Neue", Arial, sans-serif`. The specimen loads Lato 400 and 700 from Google Fonts; that is its only external request. For the product, self-host the two weights.

### Icons: Lucide, stroke 1.25

The reference icons are outline icons with a thin stroke. Measured on the rail gear (shot 2) and the bell tile icon (shot 1): ink area and bounding box, against Lucide, Tabler and Phosphor rendered at the same scale.

| | Gear, 24 px box: bounding box, ink | Bell, 20 px box: bounding box, ink |
|---|---|---|
| Reference | 19 x 20, 39.7 | 14 x 16, 29.5 |
| Lucide, stroke 1 | 19 x 20, 35.5 | 16 x 17, 24.0 |
| Lucide, stroke 1.25 | 19 x 20, 45.6 | 16 x 17, 29.3 |
| Lucide, stroke 1.5 | 19 x 21, 55.3 | 16 x 18, 33.8 |
| Lucide, stroke 2 (default) | 19 x 21, 73.3 | 17 x 18, 45.1 |
| Tabler, stroke 1.25 | 19 x 19, 44.8 | 13 x 16, 28.4 |
| Phosphor Thin | 18 x 18, 28.4 | 14 x 15, 17.1 |
| Phosphor Light | 19 x 18, 42.6 | 15 x 16, 26.4 |
| Phosphor Regular | 19 x 19, 57.6 | 15 x 16, 35.3 |

Lucide and Tabler fit at a stroke between 1 and 1.25, and Phosphor in its Light weight; the default stroke of 2 and Phosphor Regular are too heavy. Lucide (ISC License) is specified: 24 px box in the rail, 20 px elsewhere, 16 px and 12 px for inline marks, `stroke-width: 1.25`, round caps and joins, `currentColor`. Tabler (MIT) at 1.25 and Phosphor Light (MIT) are equal alternatives; Lucide was chosen because its stroke width can be set exactly. The specimen inlines the Lucide paths it uses as an SVG sprite.

## Verification

`specimen.html` was rendered in headless Chrome with `deviceScaleFactor: 0.941`, each view at the viewport width of its reference frame. The same measurement code then ran on the reference and on the render; only the scan window was shifted by the crop of the frame. Views: b against shot 2, c against shot 6, d against shot 1, e against shot 5, f against shot 8, g against shot 3. View a (shell) is checked through the shell of view d.

Result: 79 of 84 dimensions agree within 1 px at reference scale. The largest difference is 3.4 px, a sum over five stacked cards; the largest difference of a single element is 1.3 px. All sampled colours agree within 4 levels per channel, which is the spread between screenshots.

| Dimension | Shot | Reference (raw px) | Specimen render (raw px) | Difference (px) | Reference in CSS px |
|---|---|---|---|---|---|
| Top bar height | 1 | 47.2 | 47.2 | -0.0 | 50.2 |
| Rail width incl. border (border line position + 1) | 1 | 47.0 | 47.0 | +0.0 | 49.9 |
| Rail icon pitch (2nd to 4th icon, bounding box centres / 2) | 2 | 41.3 | 41.5 | +0.3 | 43.8 |
| Table row height (pitch of 10 row lines) | 2 | 30.1 | 30.2 | +0.1 | 32.0 |
| Table row height, sensor table | 3 | 30.1 | 30.1 | +0.0 | 32.0 |
| Search field height | 2 | 30.1 | 30.2 | +0.1 | 32.0 |
| Search field width | 2 | 232.7 | 233.2 | +0.6 | 247.3 |
| Top bar to search field | 2 | 14.9 | 14.9 | +0.0 | 15.8 |
| Search field to first row line (header 32 + gap 16) | 2 | 44.2 | 45.1 | +0.9 | 47.0 |
| Selected row height | 2 | 31.2 | 30.4 | -0.8 | 33.2 |
| Title input height | 1 | 30.1 | 30.2 | +0.1 | 32.0 |
| Title input width | 1 | 344.7 | 345.4 | +0.8 | 366.3 |
| Primary button height | 1 | 29.8 | 30.1 | +0.3 | 31.7 |
| Primary button width | 1 | 67.9 | 68.7 | +0.8 | 72.1 |
| Input to button gap | 1 | 7.5 | 7.5 | +0.0 | 8.0 |
| Builder card width (border to border) | 1 | 419.3 | 419.0 | -0.3 | 445.6 |
| Card gutter | 1 | 8.7 | 8.3 | -0.4 | 9.2 |
| Rail edge to first card | 1 | 16.0 | 16.0 | +0.0 | 17.0 |
| Title input to card | 1 | 7.3 | 7.5 | +0.1 | 7.8 |
| Card top to tile top | 1 | 48.6 | 49.0 | +0.4 | 51.6 |
| Tile height | 1 | 59.3 | 59.3 | -0.0 | 63.1 |
| Tile pitch (width + gap) | 1 | 66.3 | 66.0 | -0.3 | 70.5 |
| Tile gap | 1 | 8.6 | 8.5 | -0.1 | 9.1 |
| Checkbox size (border centres + 1 border) | 1 | 15.1 | 15.1 | +0.0 | 16.0 |
| Checkbox row pitch | 1 | 26.3 | 26.3 | +0.0 | 28.0 |
| Tiles to first checkbox | 1 | 16.1 | 15.9 | -0.1 | 17.1 |
| Text input height (border to border + 1) | 1 | 30.3 | 30.0 | -0.3 | 32.1 |
| Slider track height | 1 | 3.6 | 3.9 | +0.2 | 3.9 |
| Slider track length | 1 | 315.2 | 316.1 | +0.9 | 335.0 |
| Slider filled length | 1 | 187.6 | 187.2 | -0.4 | 199.4 |
| Trigger card height | 1 | 333.4 | 334.1 | +0.7 | 354.3 |
| Scope inner panel top below card top | 1 | 86.6 | 86.3 | -0.3 | 92.0 |
| Scope search field height | 1 | 30.6 | 30.2 | -0.3 | 32.5 |
| Scope list checkbox pitch | 1 | 26.2 | 26.4 | +0.2 | 27.8 |
| Scope panel height | 1 | 183.2 | 184.0 | +0.8 | 194.7 |
| Modal width | 6 | 320.0 | 319.9 | -0.1 | 340.1 |
| Modal input height | 6 | 31.0 | 31.0 | +0.0 | 32.9 |
| Modal input to input pitch | 6 | 59.0 | 58.0 | -1.0 | 62.7 |
| Modal side padding | 6 | 19.0 | 18.8 | -0.1 | 20.2 |
| Modal button height | 6 | 30.0 | 30.1 | +0.0 | 31.9 |
| Modal last input to buttons | 6 | 18.8 | 18.4 | -0.4 | 20.0 |
| Modal buttons to bottom edge | 6 | 18.1 | 18.7 | +0.6 | 19.2 |
| Modal Proceed button width | 6 | 137.1 | 137.3 | +0.2 | 145.7 |
| Modal Proceed button to modal edge | 6 | 18.9 | 18.9 | -0.1 | 20.1 |
| Modal height | 6 | 458.1 | 459.0 | +0.9 | 486.9 |
| Modal top to first input | 6 | 302.0 | 302.8 | +0.8 | 320.9 |
| Settings nav item height | 8 | 30.4 | 30.1 | -0.4 | 32.3 |
| Settings nav selected item width | 8 | 191.6 | 190.4 | -1.3 **> 1 px** | 203.6 |
| Settings nav width (rail border to nav border) | 8 | 206.5 | 207.0 | +0.5 | 219.4 |
| Form input height | 8 | 30.3 | 30.4 | +0.1 | 32.2 |
| Form input width | 8 | 327.0 | 328.0 | +1.0 | 347.5 |
| Segmented track height | 8 | 30.5 | 30.3 | -0.2 | 32.4 |
| Form row pitch (input top to track top = 3 rows) | 8 | 135.1 | 135.7 | +0.6 | 143.6 |
| Form primary button height | 8 | 29.9 | 30.1 | +0.2 | 31.8 |
| Segmented control height (border to border + 1) | 3 | 30.0 | 30.2 | +0.2 | 31.9 |
| Search to segmented control gap | 3 | 8.1 | 7.7 | -0.4 | 8.6 |
| Filter sidebar card width (border to border + 1) | 5 | 229.5 | 229.8 | +0.3 | 243.9 |
| Filter card to card gap (Flagged to Event type) | 5 | 8.4 | 8.7 | +0.3 | 8.9 |
| Radio outer diameter (ring centres + 1 border) | 8 | 15.5 | 15.0 | -0.5 | 16.5 |
| Radio to radio pitch (All to Custom) | 8 | 52.4 | 52.8 | +0.3 | 55.7 |
| Segmented selected pill height | 8 | 33.0 | 33.0 | +0.0 | 35.1 |
| Filter stack: top of search card to top of the sixth card | 5 | 199.9 | 203.3 | +3.4 **> 1 px** | 212.4 |
| Type header text, left edge from table left | 2 | 29.4 | 30.0 | +0.6 | 31.3 |
| Name header text, left edge from table left | 2 | 86.4 | 87.0 | +0.6 | 91.9 |
| Status column text, left edge from table left | 2 | 255.4 | 256.0 | +0.6 | 271.5 |
| Last column header, left edge from table left | 2 | 1052.4 | 1053.0 | +0.6 | 1118.4 |
| Status dot centre from table left | 2 | 12.9 | 13.0 | +0.1 | 13.8 |
| Status dot diameter | 2 | 7.0 | 6.0 | -1.0 | 7.4 |
| Header text centre above first row line | 2 | -14.3 | -15.4 | -1.0 **> 1 px** | -15.2 |
| Row text centre below first row line | 2 | 15.7 | 14.6 | -1.0 **> 1 px** | 16.7 |
| Card title text left edge from card border | 1 | 38.0 | 37.0 | -1.0 | 40.4 |
| Card title text centre below card top | 1 | 24.6 | 24.3 | -0.3 | 26.1 |
| Tile label centre below tile top (LPR) | 1 | 41.5 | 41.3 | -0.2 | 44.1 |
| Checkbox label left edge from checkbox border (Person) | 1 | 23.0 | 24.0 | +1.0 | 24.4 |
| Breadcrumb text centre below top bar | 1 | 24.3 | 23.3 | -1.0 | 25.8 |
| Create label centre in button (from button top) | 1 | 15.1 | 14.9 | -0.2 | 16.0 |
| Modal title centre below modal top | 6 | 28.0 | 29.2 | +1.2 **> 1 px** | 29.8 |
| Form label left edge from nav border (Name) | 8 | 31.5 | 32.0 | +0.5 | 33.5 |
| Radio label left edge from radio ring (All) | 8 | 22.3 | 22.0 | -0.3 | 23.7 |
| Modal corner radius (top left) | 6 | 4.3 | 3.5 | -0.8 | 4.5 |
| Modal corner radius (bottom right) | 6 | 4.3 | 3.8 | -0.5 | 4.5 |
| Primary button radius | 1 | 2.8 | 3.8 | +1.0 | 2.9 |
| Modal input radius | 6 | 3.8 | 3.8 | +0.0 | 4.0 |
| Disabled button radius | 6 | 3.0 | 3.3 | +0.3 | 3.2 |

| Colour | Shot | Reference (median of patch) | Specimen render | Largest channel difference |
|---|---|---|---|---|
| Top bar | 1 | `#f4f4f7` | `#f4f4f7` | 0 |
| Page | 1 | `#ffffff` | `#ffffff` | 0 |
| Input fill | 1 | `#f6f6f6` | `#f6f6f6` | 0 |
| Accent (primary button) | 1 | `#016ffe` | `#006fff` | 1 |
| Selected row | 2 | `#e6f0ff` | `#e6f0ff` | 0 |
| Scrim over page | 6 | `#5d5d5d` | `#5c5c5c` | 1 |
| Scrim over top bar | 6 | `#585858` | `#585859` | 1 |
| Disabled primary button | 6 | `#cce2ff` | `#cce2ff` | 0 |
| Secondary button | 6 | `#fbfbfb` | `#fbfbfb` | 0 |
| Nav selected row | 8 | `#f4f4f7` | `#f4f4f7` | 0 |
| Segmented track | 8 | `#f4f4f7` | `#f4f4f7` | 0 |
| Checked checkbox | 1 | `#0072ff` | `#006fff` | 3 |
| Slider track, filled | 1 | `#006cfd` | `#006fff` | 3 |
| Slider track, empty | 1 | `#efefef` | `#f0f0f0` | 1 |
| Series checkbox purple | 3 | `#a151e0` | `#a151e0` | 0 |
| Series checkbox cyan | 3 | `#46c7ff` | `#46c7ff` | 0 |
| Status dot | 2 | `#3bcb6a` | `#3bcc66` | 4 |

### Residual differences

Dimensions that differ by more than 1 px, and which value I believe:

| Item | Reference | Specimen | Which is right |
|---|---|---|---|
| Filter sidebar stack, top of the first card to top of the sixth (shot 5) | 199.9 raw px (212.4 CSS px at 0.941) | 203.3 raw px (216 CSS px) | Every card and gap is within 1 px of the reference, but all are 0.3 to 0.9 px larger, and it adds up to 3.4 px. 216 CSS px is what 32 px controls, 8 px gaps and 8 px padding give. The controls in shot 5 measure 29.75 raw px, which is 32 CSS px at a scale of 0.930, and 216 px at 0.925 is 199.8. I believe the tokens and suspect that shot 5 is scaled about 1 % smaller than the other frames. This is not proven: its checkbox rows (22.5 raw px) still fit 0.9375 |
| Settings nav selected item width | 203.6 CSS px | 203 | Follows from 220 - 1 - 8 - 8. The reference has about 8.5 px left and 6.5 px right of the item; I believe the symmetric 8 px and treat the difference as blur of the nav border |
| Modal title, vertical centre | 29.8 CSS px below the modal top | 31.0 | The box is where the tokens put it (20 + 10). The 1.2 raw px is the position of Lato's glyphs in the line; not corrected |
| Table text, vertical centre in the row and in the header (1.0 to 1.1 raw px) | 16.7 CSS px below the rule | 15.5 | Same cause: Lato sits about 1 px higher in a 32 px row than the reference face. The row geometry agrees (30.1 against 30.2) |

Differences that the table does not show:

- **Text widths.** Strings are 1 to 4 % wider or narrower than in the references, and figures up to 12 % wider, because of the substituted typeface. Anything sized by its text (buttons, segmented items, badges) differs accordingly by a few pixels.
- **Icons.** Shapes are Lucide's, not the reference's.
- **Photographs** are grey boxes, so thumbnail and picture areas cannot be compared by pixel. Thumbnail size and gap were measured by hand on shot 5 (166.5 and 7.5 raw px); the render gives 167 and 7.
- **Chart.** The grid pitch is set to the measured 32.6 px; the curves are made-up data and were not compared.
- **Mean luminance difference** of the overlays, for orientation: view f 1.3, d 2.3, c 3.4, g 4.9, b 6.9 of 255 (different sample text accounts for most of it). View e was not compared this way because of the photographs.

The overlay and difference images contain reference pixels and are therefore not in the repository.

## Not measured reliably

Everything here is an estimate, not a measurement.

| Item | Why | Best estimate |
|---|---|---|
| Hover, pressed and focus states of buttons, inputs, tiles, tabs | Not visible in any screenshot | `--color-accent-hover #0062e0`, `--color-accent-pressed #0056c7`; 2 px accent focus ring with 2 px offset; 1 px accent inset ring on a focused input |
| Error and validation states | Not visible | Use `--color-status-danger` for the border and helper text |
| Dark mode | Only the dark panel in shot 9, over video | Specified from the settings design (Task 42); see "Dark theme" |
| Modal shadow | Invisible on a 64 % black scrim | `0 8px 32px rgba(0,0,0,0.24)` |
| Toast shadow | Visible but too soft to fit in a compressed frame | `0 4px 16px rgba(0,0,0,0.12)` |
| Shadow of the selected segmented pill and of the slider thumb | One or two pixels | `0 1px 2px rgba(0,0,0,0.08)` |
| Checkbox and radio outline colour | A blurred 1 px line; integrates to `#bcbcbc` to `#c1c1c1` (checkbox) and `#a9a9a9` to `#b4b4b4` (radio) | `#c0c0c0` |
| Secondary text colour | The darkest stroke pixel is `#505254`; the true colour may be darker | `#50545a` |
| Placeholder text colour | Thin light text; darkest pixel `#c6c6c8` | `#bdbdc0` |
| Tick stroke in the checkbox, line weight in the chart | About one raw pixel | 1.5 px and 1.25 px |
| Status dot diameter | 6.4 to 6.6 raw px with blur; 6 px in the render measures the same 7.0 as the reference | 6 px |
| Toggle switch (shot 4 "Map View") | WebP frame, bottom edge | About 32 x 18 px, accent when on, white thumb; no token |
| Compact button (shot 4 "Save") | One WebP measurement, 26.6 px | 28 px (`--size-control-sm`) |
| Thumbnail overlay opacity | Over photographs | Black at 50 % |
| Open select list, tooltip, date picker, pagination, empty and loading states | Not visible | Not specified |
| Top bar 16 px title in shots 4 and 11 | Not measured; a different product shell | Not specified |
| Rail bottom padding | The frames are cropped at the bottom | 12 px, same as the top |
| Timeline line colour | `#92aad0` to `#98afd3`, next to an image | Accent at 40 %, `#99c5ff` |
| Label to input gap | 5.1 px in the modal, 2.4 px in shot 1 | 6 px and 4 px (`.field`, `.field--compact`) |
