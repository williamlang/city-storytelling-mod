# 12 — Raster and map image

Files: `Storyteller/GeoTiffReader.cs`, `Storyteller/PngWriter.cs`, `Storyteller/Raster.cs`, `Storyteller/MapCoords.cs`, and the `map.png` part of `Storyteller/CartoProcessor.cs`.

All pure C#, no Unity or game references, compiled as source into the .NET Framework 4.8 test project.

Depends on: [11](11-carto-processor.md) for `Road`, `District`, `Building`, `BuildingClass`, `Footprint` and `RasterSummary`. The input files come from [10](10-carto-export.md).

## GeoTiffReader

Reads the one TIFF shape Carto writes, and throws on anything else instead of misreading it.

```csharp
namespace CityStoryMod.Storyteller
public static class GeoTiffReader
{
    public class Grid
    {
        public int Width, Height;
        public int[] Pixels;          // row-major, first row = north edge
        public int NoData;
        public double ScaleX, ScaleY; // metres per pixel; 0 = unknown
    }
    public static Grid Read(string path);   // null when the file does not exist
}
```

### Carto's layout

Little-endian classic TIFF, 16-bit signed samples, uncompressed, one row per strip:

| Offset | Contents |
|---|---|
| 0 | `II`, uint16 42, uint32 IFD offset |
| 8 | pixel rows, contiguous, `2 × width` bytes each |
| next | StripOffsets table, uint32 × height |
| next | StripByteCounts table |
| IFD offset | uint16 entry count, then 12-byte entries, then uint32 0 |

Elevation is typically 4096×4096 at 3.5 m per pixel, and depth 2048×2048 at 7 m. Elevation has no NoData pixels. In the depth raster, land is −32768.

### Tags read

An entry is uint16 tag, uint16 type, uint32 count, uint32 value-or-offset. Ignore other tags.

| Tag | Name | Use |
|---|---|---|
| 256, 257 | ImageWidth, ImageLength | dimensions |
| 258 | BitsPerSample | must be 16; 0 when absent, which is the same error |
| 259 | Compression | must be 1; default 1 |
| 273 | StripOffsets | start of the pixel data |
| 277 | SamplesPerPixel | must be 1; default 1 |
| 339 | SampleFormat | 1 and 3 mean unsigned; anything else, or absent, means signed |
| 33550 | ModelPixelScale | doubles at the given offset: the first is `ScaleX`, the second `ScaleY`. Read only when count ≥ 2 and 16 bytes are available there; otherwise both stay 0 |

For the numeric tags, a SHORT (type 3) fills the first two bytes of the value field. Read as a 32-bit number, that is the low half (`value & 0xFFFF`) in a little-endian file and the high half (`value >> 16`) in a big-endian one. Any other type is the full 32-bit value.

StripOffsets: count 0 gives 8. Count 1 with type LONG (4) is the value itself. Otherwise the value points to a table; take its first uint32, or 8 if that lies past the end of the file. A result of 0 becomes 8. All pixels are then read contiguously from that offset, without looking at later strips.

### Pixels

Read `width × height` 16-bit samples. Signed samples are sign-extended into `int`, and unsigned ones are zero-extended. `NoData` is −32768 for signed data and `int.MinValue` for unsigned data, which has no marker.

### Errors

Check in this order. All are `System.IO.InvalidDataException`; the tests match the words `BitsPerSample` and `Compressed`.

| Condition | Message |
|---|---|
| fewer than 16 bytes | `TIFF too short ({n} bytes).` |
| first two bytes are neither `II` nor `MM` | `Not a TIFF: byte-order marker = '{c1}{c2}'.` |
| magic is not 42 | `Bad TIFF magic: {n}.` |
| IFD offset past the end | `IFD offset {n} past end of file.` |
| IFD entries past the end | `IFD entries past end of file.` |
| width or height ≤ 0 | `Missing ImageWidth/ImageLength in IFD (w={w}, h={h}).` |
| bits per sample ≠ 16 | `Unsupported BitsPerSample {n} (only 16 supported — Carto Int16 / Norm16).` |
| samples per pixel ≠ 1 | `Unsupported SamplesPerPixel {n} (only 1 supported).` |
| compression ≠ 1 | `Compressed TIFF (compression={n}); Carto writes uncompressed.` |
| pixel data past the end | `Pixel region [{start}, {end}) past end of file (size {n}).` |

## PngWriter

```csharp
namespace CityStoryMod.Storyteller
internal static class PngWriter
{
    // rgba: width*height*4 bytes, rows top to bottom, channels R, G, B, A
    public static byte[] Encode(byte[] rgba, int width, int height);
}
internal static class Crc32     // same file
{
    public static uint Start();
    public static uint Update(uint crc, byte[] data, int offset, int length);
    public static uint Finish(uint crc);
}
```

Why it is hand-written: the image must be a raster, because a model given an SVG receives XML text rather than a picture. Unity's encoder would make this file untestable outside the game.

Argument errors: null buffer throws `ArgumentNullException`; a non-positive dimension throws `ArgumentOutOfRangeException`; a buffer shorter than `width * height * 4` throws `ArgumentException`.

Output, in order:

1. Signature `137 80 78 71 13 10 26 10`.
2. `IHDR`, 13 bytes: width and height as big-endian uint32, bit depth 8, colour type 6 (RGBA), compression 0, filter 0, interlace 0.
3. One `IDAT` with the whole image. Each row is preceded by filter byte 0 (None). The data is wrapped as zlib: bytes `78 9C`, then raw DEFLATE from `DeflateStream` with `CompressionLevel.Optimal`, then the Adler-32 of the uncompressed data, big-endian.
4. `IEND`, empty.

A chunk is a big-endian uint32 length, 4 ASCII type bytes, the data, and a big-endian CRC-32 over type and data. CRC-32 is the standard reflected form with polynomial `0xEDB88320`, initial value and final XOR `0xFFFFFFFF`. Adler-32 uses modulus 65521 with `a` starting at 1 and `b` at 0.

## Raster

A small software rasteriser over an RGBA buffer. Coordinates are pixels, with the origin at the top left and y pointing down. Callers convert from world coordinates.

```csharp
namespace CityStoryMod.Storyteller
internal readonly struct Rgba
{
    public readonly byte R, G, B, A;
    public Rgba(byte r, byte g, byte b, byte a = 255);
    public static bool TryParseHex(string hex, out Rgba color);
}

internal sealed class Raster
{
    public readonly int Width, Height;
    public readonly byte[] Pixels;     // Width*Height*4, RGBA, top row first
    public Raster(int width, int height);   // non-positive size: ArgumentOutOfRangeException
    public void Clear(Rgba color);
    public void BlendPixel(int x, int y, Rgba c);
    public void FillRect(double x, double y, double w, double h, Rgba c);
    public void FillCircle(double cx, double cy, double radius, Rgba c);
    public void FillPolygon(IReadOnlyList<double> xs, IReadOnlyList<double> ys, Rgba c);
    public void DrawThickSegment(double x0, double y0, double x1, double y1, double width, Rgba c);
    public void DrawPolyline(IReadOnlyList<double> px, IReadOnlyList<double> py, double width, Rgba c);
    public void DrawPolylines(IEnumerable<(IReadOnlyList<double> xs, IReadOnlyList<double> ys)> lines, double width, Rgba c);
    public byte[] ToPng();             // PngWriter.Encode(Pixels, Width, Height)
}
```

**`TryParseHex`** accepts `#rrggbb` (alpha 255) and `#rrggbbaa`, in either case. Anything else returns false: null, empty, no `#`, another length, or a non-hex digit.

**`Clear`** writes the colour, including its alpha, to every pixel.

**`BlendPixel`** ignores pixels outside the image and colours with alpha 0. Alpha 255 overwrites. Otherwise, per channel with integer division:

```
out = (c·a + dst·(255 − a)) / 255        alpha becomes 255
```

**`FillRect`** covers columns `floor(x)` to `ceil(x + w) − 1` and rows `floor(y)` to `ceil(y + h) − 1`, clamped to the image, and blends each pixel.

**`FillCircle`** does nothing for a radius ≤ 0. Otherwise it blends every pixel whose centre `(px + 0.5, py + 0.5)` is within `radius` of the centre, inclusive.

**`FillPolygon`** is an even-odd scanline fill; the outline closes itself. It does nothing with fewer than 3 points or lists of different lengths. For each row from `max(0, floor(minY))` to `min(Height − 1, ceil(maxY))`:

1. The scanline is at `row + 0.5`. An edge crosses it when one end is `<=` the scanline and the other is `>`.
2. Collect the crossing x values and sort them. Skip the row if there are fewer than 2.
3. For each pair, blend from `Math.Round(x1)` to `Math.Round(x2)`, inclusive, clamped to the image.

**`DrawThickSegment`** fills the rectangle of the given full width along the segment with `FillPolygon`, then fills a circle of radius `width / 2` at each end. A segment shorter than `1e-6` is just one circle.

**`DrawPolyline`** draws one thick segment per consecutive pair. It does nothing with fewer than 2 points or lists of different lengths. Use it for opaque colours: a translucent one gets darker wherever the round ends of two segments overlap.

**`DrawPolylines`** strokes all lines as one shape. It draws them opaque onto an empty raster of the same size, then blends the colour once into every pixel that was covered there. Joints, crossings and shared stretches look like the rest of the line. It costs one pass over the image per call, so call it once per layer rather than once per line.

## map.png

`CartoProcessor.RenderCombinedMapPng` draws terrain, water, zoning, districts, roads and services in one image. It is the storyteller's visual anchor. A finished city takes about 100 KB.

The image contains **no text, no legend and no intersection markers**, because there is no font in this pure-C# path. Names live in the markdown files, and the colour meanings are explained to the storyteller in the template ([19](19-template-playbook.md), [20](20-template-commands-and-files.md)). When a colour changes here, change it there.

### Extent and size

The extent is the footprint when it has geometry. Otherwise it is the box around every road vertex and every district's bounding box. Return null when there is no extent or either side is not positive.

Content is 1200 px wide with 24 px padding on every side:

```
scale = 1200 / worldWidth
drawW = worldWidth·scale        drawH = worldHeight·scale
image = Math.Round(drawW + 48) × Math.Round(drawH + 48)

SX(x) = 24 + (x − minX)·scale        SY(y) = 24 + (maxY − y)·scale
```

A standard map gives 1248 × 1256. The road list must not be null; the district, building and raster arguments may be.

### Layers, back to front

| # | Layer | Drawn as |
|---|---|---|
| 1 | Background | `Clear` with `#1a2330`; visible only in the padding and where terrain is missing |
| 2 | Terrain and water | 192 × 192 cells, only with an elevation grid and at least one map tile |
| 3 | Zoning | footprint fill for the zoned classes |
| 4 | District outlines | 1.0 px, white at alpha 140, no fill, all in one `DrawPolylines` call. Each line runs through every vertex and back to the first |
| 5 | Unnamed roads | 1.0 px, `(40, 40, 40)` at alpha 178, all in one `DrawPolylines` call |
| 6 | Named roads | 2.6 px for highways, else 1.6 px, opaque |
| 7 | Services | footprint fill, plus a disc of radius 3.2 px at the centroid |
| 8 | North arrow | white, top right |

Buildings without a polygon and roads with fewer than 2 vertices are skipped. Null vertices are dropped, and a fill needs at least 3 left. One call per translucent layer matters for the roads: Carto cuts them into a segment per block, and blending each segment on its own would put a dark dot on every junction.

**Terrain.** The rasters always cover the whole map, so they are drawn only when the extent does too, which means `footprint.TileCount > 0`. An extent that comes from districts or roads is only part of the map; there the background stays visible.

Downsample elevation, and depth if present, to 192 × 192. Cells are `drawW / 192` by `drawH / 192`, starting at (24, 24), drawn row by row from the top left. Fill each with `FillRect`, adding 0.6 px to its width and height so no gaps show between cells.

- The elevation range is the summary's `Min` and `Max`. Without a summary, use the range of the downsampled cells, ignoring empty ones.
- The maximum depth is the water summary's `Max` when it is above 0, else 1.
- A missing depth grid counts as depth 0 everywhere.

**Zoning colours:**

| Class | Colour | Alpha |
|---|---|---|
| `Residential` | `#33b864` green | 155 |
| `Commercial` | `#2f80ed` blue | 155 |
| `Office` | `#15b3c4` cyan | 160 |
| `Industrial` | `#e0a020` amber | 165 |
| `Other` | `#8a9296` grey | 140 |

**Service colours:**

| Class | Colour | Alpha |
|---|---|---|
| `ServiceFire` | `#e0392b` red | 235 |
| `ServicePolice` | `#1f3fb0` dark blue | 235 |
| `ServiceHealth` | `#ff5ea0` pink | 235 |
| `ServiceEducation` | `#f5a623` orange | 235 |
| `ServicePower` | `#f4d011` yellow | 235 |
| `ServiceWater` | `#19b8d8` cyan | 235 |
| `ServicePark` | `#27d367` bright green | 220 |
| `ServiceTransport` | `#9b59b6` purple | 235 |
| `ServiceOther` | `#cfd3d8` light grey | 225 |

`Decoration` is never drawn.

**Named roads.** Group by exact name and sort the groups (ordinal). Colours go by group index, wrapping: `#d62728`, `#1f5fb0`, `#0a9655`, `#b035a6`, `#e6a700`, `#1da0c8`, `#222222`, `#7b3f00`. A group is a highway when any segment's `Category` contains `Highway`, ignoring case.

**North arrow**, with `x = imageWidth − 36`: a 2.4 px line from (x, 30) to (x, 48), and a triangle (x − 5, 30), (x + 5, 30), (x, 22).

### DownsampleGrid

Block average to `dstW × dstH`, row-major. Cell `(dx, dy)` covers source columns from `dx·srcW / dstW` up to but not including `(dx + 1)·srcW / dstW`, with integer division in `long`, and at least one column. Rows work the same way.

Skip NoData pixels. The result is `(int)(sum / count)` in integer division, or `int.MinValue` when the block holds only NoData.

### TerrainCellRgba

1. If `depth > 0`, it is water: `t = min(1, depth / depthMax)`, or 0 when `depthMax <= 0`. Return the water ramp at `t`.
2. Else if `elev == int.MinValue`, return false. The cell is not drawn.
3. Else it is land: `t = (elev − elevMin) / (elevMax − elevMin)`, or 0 when the range is not positive. Return the land ramp at `t`.

| Land `t` | R, G, B | | Water `t` | R, G, B |
|---|---|---|---|---|
| 0.00 | 60, 110, 60 | | 0.00 | 150, 200, 230 |
| 0.25 | 130, 165, 80 | | 0.50 | 70, 130, 190 |
| 0.50 | 200, 175, 100 | | 1.00 | 25, 60, 105 |
| 0.75 | 150, 115, 80 | | | |
| 1.00 | 235, 230, 220 | | | |

Interpolate linearly between stops, clamp outside them, and truncate each channel to an integer. Colours are opaque.

## MapCoords

```csharp
namespace CityStoryMod.Storyteller
public static class MapCoords
{
    public const double XScale = 0.9973;
    public const double ZScale = 1.0040;
    public static void RecenteredToWorld(double x, double y, out double worldX, out double worldZ);
}
```

Converts the storyteller's coordinates (metres from the map centre, +x east, +y north) to game world space (+x east, +z north), so the camera can fly to a place the storyteller mentions ([16](16-panel-bridge.md)):

```
worldX = x / XScale        worldZ = y / ZScale
```

There is no axis swap, no sign change and no offset: the recentring in [11](11-carto-processor.md) puts the origin on the game's (0, 0) whenever the export has map tiles. The scales were measured. They come from combining Carto's UTM projection with the flat 111,320 m per degree used in [11](11-carto-processor.md), and they match a real export, where a 14,336 m map prints as 14.30 km × 14.40 km. If clicked coordinates land visibly off target, this is the place to correct it.

## Acceptance

**GeoTiffReader**, with a synthetic file in Carto's layout:

| Input | Expected |
|---|---|
| Missing path | null |
| 3×2, pixels 0..5 | width 3, height 2, the same pixels, `NoData` −32768 |
| Pixels −32768, −1, 0, 1, 32767, −50 | unchanged, sign preserved |
| ModelPixelScale 7.5, 7.5 | `ScaleX` and `ScaleY` 7.5 |
| No ModelPixelScale | both 0 |
| Compression patched to 5 | `InvalidDataException` containing `Compressed` |
| BitsPerSample patched to 8 | `InvalidDataException` containing `BitsPerSample` |
| The same layout in big-endian order (`MM`) | the same size and pixels |

**PngWriter**

| Input | Expected |
|---|---|
| 3×2 buffer | signature; `IHDR` at bytes 12–15; big-endian 3 at 16 and 2 at 20; byte 24 is 8 and byte 25 is 6 |
| 1×1 buffer | `IEND` occupies the 4 bytes that start 8 from the end |
| 4-byte buffer for 2×2 | `ArgumentException` |

Any standard decoder must open the result and return the same pixels.

**Rgba and Raster**

| Call | Expected |
|---|---|
| `TryParseHex("#1a2330")` | 0x1a, 0x23, 0x30, alpha 255 |
| `TryParseHex("#10203040")` | alpha 0x40 |
| `"1a2330"`, `"#12"`, `"#12345"`, `"#1234zz"`, null | false |
| `FillRect(2, 2, 4, 4)` on 10×10 | (3,3) painted; (0,0) and (9,9) not |
| `FillRect(3, 3, 10, 10)` on 5×5 | does not throw; (4,4) painted |
| White at alpha 128 over black | channel between 120 and 135, alpha 255 |
| Triangle (2,2), (2,16), (16,16) on 20×20 | (4,14) painted; (15,3) not |
| 3 px segment (2,10) to (18,10) on 20×20 | (10,10) painted; (10,2) not |
| `DrawPolylines` at alpha 128 with a bend, a joint of two lines and a crossing | every painted pixel has the same colour |

**map.png**

| Input | Expected |
|---|---|
| No roads, districts, buildings or rasters, and a footprint without geometry | null |
| 3200 × 3200 m footprint with a 32×32 elevation grid | a valid PNG, 1248 × 1248 |
| The same grid with depth, water summary and roads | a valid PNG |
| An elevation grid and a footprint with `TileCount` 0 | the same image as without the grid |
| An unnamed road cut in two at a vertex | the same image as the uncut road |
| A district ring with and without the repeated first vertex | the same image |
| `TerrainCellRgba(0, 5, 0, 1000, 10)` | true; blue is the largest channel |
| `TerrainCellRgba(int.MinValue, 0, 0, 1000, 10)` | false |
| `TerrainCellRgba(1000, 0, 0, 1000, 10)` | true; every channel above 200 |
| `DownsampleGrid` of 0..15 (4×4) to 2×2 | 2, 4, 10, 12 |
| `DownsampleGrid` of an all-NoData 2×2 to 1×1 | `int.MinValue` |

**MapCoords:** (0, 0) maps to (0, 0). (820, 1140) maps to (820 / 0.9973, 1140 / 1.0040). (−30, −1200) stays negative on both axes.

## Known issues

- **Water looks wider on the image than it is.** NoData is skipped in the average, so a single water pixel turns its whole cell (about 75 m) blue. This keeps narrow rivers visible. The percentages in `water.md` come from the full-resolution grid and are not affected.
