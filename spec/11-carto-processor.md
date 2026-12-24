# 11 — Carto processor

File: `Storyteller/CartoProcessor.cs`. Pure C# with Newtonsoft.Json; no Unity or game references. It must compile on .NET Framework 4.8, because the test project links it as source.

Depends on: [05](05-city-folder.md) (`TextUtils.Slugify`), [12](12-raster-and-map-image.md) (`GeoTiffReader`, `Raster`, `PngWriter`, and the `map.png` rendering rules). Input comes from [10](10-carto-export.md).

## Purpose

Turns Carto's raw GeoJSON and GeoTIFF files into small markdown files, a road diagram and a map image that the storyteller can read. The storyteller never opens the raw files. All geometry work (centroids, adjacency, bearings, areas, coastline) happens here, so that the text it reads is already in words and rounded numbers.

## Public API

All members are static on `public static class CartoProcessor` in namespace `CityStoryMod.Storyteller`. The nested types are nested inside it (`CartoProcessor.District`). Members marked `internal` are called by the tests, which compile this file into their own assembly.

```csharp
public static Result Process(string cartoDir);          // cartoDir = <cityDir>/carto

internal static List<District> ParseDistricts(string geoJson);
internal static List<MapTile>  ParseMapTiles(string geoJson);
internal static List<Building> ParseNamedBuildings(string geoJson);
internal static List<Building> ParseBuildingsForMap(string geoJson);
internal static List<Road>     ParseRoads(string geoJson);

internal static void RecenterCoordinates(List<District> districts, List<Building> buildings);
internal static void RecenterCoordinates(List<District> districts, List<Building> buildings,
    List<MapTile> mapTiles, List<Road> roads, List<Building> mapBuildings = null);
internal static void ComputeAdjacency(List<District> districts);
internal static void AssignBuildingsToDistricts(List<Building> buildings, List<District> districts);
internal static Footprint ComputeFootprint(List<MapTile> mapTiles, List<District> districts);
internal static List<Intersection> ComputeIntersections(List<Road> roads, double cellSizeM = 50.0);
internal static (double x, double y, bool hasGeometry) RoadGroupCentroid(IEnumerable<Road> segments);

internal static bool   PointInPolygon(double x, double y, double[][] verts);
internal static string QuadrantOfPoint(double x, double y);
internal static string QuadrantOf(long idx, int width, int height);
internal static string BearingLabel(double fromX, double fromY, double toX, double toY);

internal static BuildingClass ClassifyBuildingForMap(string name, string category, string objectType,
    int resident, int employee, string zoning = null);
internal static bool TryClassifyZoning(string zoning, out BuildingClass cls);

internal static GeoTiffReader.Grid SafeReadTiff(string path);
internal static RasterSummary ComputeElevationSummary(GeoTiffReader.Grid grid);
internal static RasterSummary ComputeWaterSummary(GeoTiffReader.Grid grid);
internal static RasterSummary TryProcessElevation(string cartoDir, string processedDir);
internal static RasterSummary TryProcessWater(string cartoDir, string processedDir);
internal static string ClassifyTerrain(double stdev, double relief, double mean);
internal static string ClassifyWater(double percent, double[] qPercent, double complexity);

internal static string RenderDistrictMarkdown(District d);
internal static string RenderIndexMarkdown(List<District> districts, List<Building> allBuildings);
internal static string RenderIndexMarkdown(List<District> districts, List<Building> allBuildings,
    List<Road> roads, Footprint footprint);
internal static string RenderIndexMarkdown(List<District> districts, List<Building> allBuildings,
    List<Road> roads, Footprint footprint, RasterSummary elevation, RasterSummary water);
internal static string RenderElevationMarkdown(RasterSummary s);
internal static string RenderWaterMarkdown(RasterSummary s);
internal static string RenderRoadsMarkdown(List<Road> roads);
internal static string RenderRoadsSvg(List<Road> roads, List<District> districts, Footprint footprint);

// Specified in 12:
internal static byte[] RenderCombinedMapPng(List<Road> roads, List<District> districts, List<Building> buildings,
    Footprint footprint, GeoTiffReader.Grid elevation, GeoTiffReader.Grid depth,
    RasterSummary elevSummary, RasterSummary waterSummary);
internal static int[] DownsampleGrid(GeoTiffReader.Grid grid, int dstW, int dstH);
internal static bool TerrainCellRgba(int elev, int depth, int elevMin, int elevMax, int depthMax, out Rgba color);
```

The shorter `RenderIndexMarkdown` overloads pass an empty road list and null for whatever they lack.

### Types

All fields are public. Collections are initialised to empty; other fields have no initialiser.

```csharp
public class Result {
    bool Success; string ErrorMessage;
    int DistrictsWritten, NamedBuildingsAssigned, RoadsWritten, MapTilesParsed;
    bool ElevationWritten, WaterWritten;
    string IndexPath;
}

public class RasterSummary {
    int Width, Height; long Pixels;
    int Min, Max; double Mean, StdDev;
    string Reading;                       // the classifier's sentence
    string HighQuadrant, LowQuadrant;     // "NE" etc., or null
    long WaterCells; double PercentWater;
    double[] WaterQuadrantPercent;        // [NW, NE, SW, SE]
    long CoastlineCells; double CoastlineLengthM;
    double[] CoastlineQuadrantPercent;    // [NW, NE, SW, SE]
    double ShorelineRatio;
}

internal class District {
    string Name, Slug;
    double[][] Polygon;                   // [n][2], metres; entries may be null
    double CentroidX, CentroidY, MinX, MinY, MaxX, MaxY, AreaM2;
    Dictionary<string, double> CartoProperties;
    List<DistrictBorder> Borders;
    List<Building> Buildings;
}
internal class DistrictBorder { string Name, Slug, Direction; }

internal class Building {
    string Name, Category;
    double CentroidX, CentroidY;
    string DistrictSlug;                  // null when outside every district
    Dictionary<string, double> CartoProperties;
    double[][] Polygon;                   // map buildings only
    BuildingClass MapClass;               // map buildings only
}

public enum BuildingClass {
    Other = 0, Residential, Commercial, Office, Industrial,
    ServiceFire, ServicePolice, ServiceHealth, ServiceEducation, ServicePower,
    ServiceWater, ServicePark, ServiceTransport, ServiceOther, Decoration
}

internal class MapTile {
    double[][] Polygon;
    double CentroidX, CentroidY, MinX, MinY, MaxX, MaxY, AreaM2;
    bool Unlocked;
}

internal class Road {
    string Name, Object, Category, Form;
    double Length;                        // metres
    int Lane, Limit;
    double[][] Centerline;                // [n][2], metres; null when there is no geometry
}

internal class Intersection { double X, Y; string Quadrant; List<string> RoadNames; }

internal class Footprint {
    int TileCount, UnlockedCount;
    double MinX, MinY, MaxX, MaxY, WidthM, HeightM;
    bool HasGeometry;
}
```

## Process

Everything runs inside one `try`. On an exception, return `Success = false` with `ErrorMessage = ex.Message`; files already written stay.

1. Read `<cartoDir>/GeoJSON/Area_Boundary.json`. If it is missing, return a failure with `Area_Boundary.json not found at {path}`. Nothing has been written at that point.
2. Parse districts and map tiles from it.
3. If `GeoJSON/Building_Boundary.json` exists, parse it twice: named buildings (for text) and map buildings (for the image). Otherwise both lists are empty.
4. If `GeoJSON/Network_Centerline.json` exists, parse roads. Otherwise the list is empty.
5. Recentre all coordinates.
6. Compute adjacency, then assign named buildings to districts, then compute the footprint.
7. Create `<cartoDir>/processed/districts/`. Delete every `*.md` in it, ignoring failures, so renamed districts leave no orphans. Write `<slug>.md` for each district.
8. If there are roads, write `roads.md`, and write `roads.svg` when the renderer returns non-null, otherwise delete it. If there are no roads, delete both.
9. Read `GeoTIFF/Elevation.tif` and `GeoTIFF/Depth.tif` once each with `SafeReadTiff`. Keep the grids for step 11: an elevation grid is about 64 MB in memory, so don't read it twice.
10. For each grid that was read, compute its summary and, if that is non-null, write `elevation.md` or `water.md`. Delete the file when there is no grid or no summary, so that no numbers from an earlier export stay behind.
11. If there is an elevation grid together with at least one map tile, or at least one road, render `map.png` from map buildings, roads, districts, footprint, grids and summaries. Write it if non-null. In every other case delete it.
12. Delete `map.svg`, an artifact of old versions, if present.
13. Write `index.md`.
14. Return success. `NamedBuildingsAssigned` counts named buildings that have a district. The other counts are list sizes. `ElevationWritten` and `WaterWritten` say whether the summary was non-null. `IndexPath` is the full path of `index.md`.

Deletions of single files are wrapped so that a failure is ignored.

Every sort in this file is stable (LINQ `OrderBy`), so ties keep parse order. That decides which building or road is "the group's first".

Text files are written with `File.WriteAllText`: UTF-8 without a byte-order mark, `Environment.NewLine` line ends. Carto's JSON files start with a byte-order mark, which `File.ReadAllText` strips.

`SafeReadTiff` calls `GeoTiffReader.Read` and returns null on any exception. `TryProcessElevation` and `TryProcessWater` read `<cartoDir>/GeoTIFF/<name>.tif`, compute the summary, write the markdown into `processedDir`, and return the summary, or null when there is no grid or no summary. `Process` does not call them; tests do.

## Input

Each file is a GeoJSON `FeatureCollection`. Coordinates are `[longitude, latitude]` in decimal degrees. Polygon rings are closed: the last point repeats the first. Real examples:

```json
{"type":"Feature","geometry":{"type":"Polygon","coordinates":[[[-1.491391021,-0.015094634],[-1.497226565,-0.012078313],[-1.500473836,-0.018223807],[-1.494550295,-0.021396228],[-1.491391021,-0.015094634]]]},
 "properties":{"Name":"Stadium District","Employee":0,"Object":"District","Resident":0,"Unlocked":false}}

{"type":"Feature","geometry":{"type":"Polygon","coordinates":[[[-1.513874227,0.053405395],[-1.513874659,0.059027019],[-1.519458629,0.059026561],[-1.519458196,0.053404981],[-1.513874227,0.053405395]]]},
 "properties":{"Name":"Map Tile 174540","Employee":0,"Object":"MapTile","Resident":0,"Unlocked":true}}

{"type":"Feature","geometry":{"type":"Polygon","coordinates":[[[-1.487254087,0.009858311],[-1.48725409,0.010074777],[-1.487469106,0.010074774],[-1.487469103,0.009858308],[-1.487254087,0.009858311]]]},
 "properties":{"Name":"Old Mill Ruins","Category":"Decoration","Employee":0,"Object":"Building","Resident":0,"Zoning":"None"}}

{"type":"Feature","geometry":{"type":"LineString","coordinates":[[-1.506605865,0.063271235],[-1.506605869,0.06327124],[-1.507167389,0.063978806]]},
 "properties":{"Name":"Hillside Highway","Category":"Highway","Form":"Normal","Lane":2,"Length":100.41626,"Limit":120,"Object":"Road"}}
```

What the values look like in practice:

- **`Category` on buildings** is a comma-separated flag list in a fixed order. Status and property flags come first (`Construction`, `Destroyed`, `Extension`, `Extractor`, `Property`, `Public`), then tags in alphabetical order. Examples: `Property`, `Public, Fire`, `Public, Park, Parking`, `Extension, Public, Education`, `Construction, Property`, `Decoration`, `None`.
- **`Zoning`** is `Residential`, `Commercial`, `Industrial`, `Office`, `None`, or a list for mixed use such as `Residential, Commercial`. Older Carto builds omit it.
- **`Category` on roads** is `Small`, `Medium`, `Large` or `Highway`, sometimes followed by more flags, as in `Medium, Bicycle, Tram`. `Form` is `Normal`, `Elevated` or `Tunnel`.
- **`Name`** is filled for practically every building and road, including generic zoned buildings (`NA Low Density Housing`) and roads that came with the map. "Named" in the output therefore doesn't mean the player chose the name.

### Degrees to metres

Multiply both longitude and latitude by `111320.0`.

Why: GeoJSON requires degrees, and Carto places the map on the equator, where one degree is about 111,320 m on both axes. No cosine correction is needed.

### Common rules

- `features` missing or not an array gives an empty list.
- Text properties are read as strings; a missing one is null. `Object` is compared exactly, case-sensitive.
- A polygon feature is skipped when `geometry.coordinates` is missing, not an array or empty, or when its first element (the outer ring) is not an array of at least 3 points. Inner rings are ignored.
- A building or road `Category` of `None` is read as null. Carto writes it for features without any category flag, so it must not be printed as if it were one.
- A point that is not an array of at least 2 numbers is malformed. Where the table says "null slot", the vertex array keeps its length and holds null there. All later code skips null vertices.
- A feature whose `properties` or `geometry` is JSON `null` may throw, which fails the whole run. `ParseRoads` must tolerate both and still keep the road.

| Parser | Keeps features where | Name | Malformed points |
|---|---|---|---|
| `ParseDistricts` | `Object` is `District` | required, not blank | null slot |
| `ParseMapTiles` | `Object` is `MapTile` | not needed | null slot |
| `ParseNamedBuildings` | `Object` is `Building`, `Extractor` or `Landfill` | required, not blank | ignored; skip the feature if no point is valid |
| `ParseBuildingsForMap` | same three | optional | dropped; skip the feature if fewer than 3 remain |
| `ParseRoads` | all features | optional | null slot |

**Districts.** `Slug` is `TextUtils.Slugify(Name)`, or `district-<n>` when that is null, where `n` is the number of districts parsed so far.

The slug is the district's file name, so it must be unique. When several districts share one, sort them by centroid, X then Y ascending. The first keeps the slug and the others get `-2`, `-3` and so on, skipping any slug that another district has by its own name. Go by position because Carto collects features in a parallel job and doesn't keep their order between exports.

`CartoProperties` takes every property whose JSON type is integer or float, except `Name` and `Object`. Booleans such as `Unlocked` are left out.

**Map tiles.** `Unlocked` accepts a boolean, an integer (non-zero is true) or a string (`bool.TryParse`). Default false.

**Named buildings.** Keep only the centroid, not the polygon. `CartoProperties` as for districts, also excluding `Category`.

**Map buildings.** Keep the polygon and centroid. `MapClass` comes from `ClassifyBuildingForMap(Name, Category, Object, Resident ?? 0, Employee ?? 0, Zoning)`.

**Roads.** One `Road` per feature, never merged. `LineString` gives the vertex array, or null when there are no coordinates. `MultiLineString` concatenates its parts into one array, or null if that is empty. Any other geometry gives null. `Length`, `Lane` and `Limit` are read as numbers, or as numeric strings in the invariant culture, defaulting to 0; `Lane` and `Limit` are truncated to int.

## Geometry

**Centroid** of a polygon is the plain mean of its non-null vertices, without the closing vertex when it repeats the first. Counting that corner twice would pull the centroid towards it. A square with corners (0,0) and (s,s) has its centroid at (0.5s, 0.5s), whether its ring is closed or not. This holds for districts, map tiles and both kinds of building.

**Bounding box** is the min and max over non-null vertices.

**Area** is the shoelace formula, absolute value, over consecutive vertex pairs with wrap-around. Pairs with a null vertex are skipped, and fewer than 3 vertices gives 0:

```
area = |Σ (a.x·b.y − b.x·a.y)| / 2
```

### Recentring

Subtract one origin from every coordinate so that later numbers are small and relative to the middle of the map.

- With map tiles, the origin is the middle of the box around all of them. The tiles cover the whole map, so this is the game's own (0, 0), which `MapCoords` relies on. Don't use the mean of the tile centroids: some maps have tiles of very different sizes, and there the mean is hundreds of metres off.
- Without tiles, it is the mean of the district centroids. With neither, do nothing.
- Shift district centroids, boxes and polygons; named-building centroids; map-building centroids and polygons; map-tile centroids, boxes and polygons; and road vertices.
- Null lists for tiles, roads and map buildings are allowed.

After this step +x is east, +y is north, and units are metres. A standard map's footprint is symmetric, `(-7149, -7198) → (7149, 7198)`. This is the frame the storyteller quotes, and `MapCoords` ([12](12-raster-and-map-image.md)) converts it back to game coordinates.

### Quadrants

Quadrant labels are `NE`, `NW`, `SE`, `SW`.

- `QuadrantOfPoint(x, y)`: north when `y >= 0`, east when `x >= 0`.
- `QuadrantOf(idx, width, height)` for a row-major raster index: null when `idx < 0` or a dimension is not positive. Otherwise `row = idx / width`, `col = idx % width`, north when `row < height / 2`, east when `col >= width / 2`, with integer division. Row 0 is the north edge.

### Bearing

`BearingLabel` returns `adjacent` when both differences are below `1e-9` in absolute value. Otherwise take `angle = atan2(dy, dx)` in degrees, add 360 if negative, and index with `(int)Math.Round(angle / 45.0) % 8` into:

`east`, `north-east`, `north`, `north-west`, `west`, `south-west`, `south`, `south-east`

### Adjacency

Two districts are adjacent when their boundaries run side by side, at most 20 m apart, for at least 40 m in total.

A district's edges are its consecutive vertex pairs with wrap-around, without pairs that contain a null vertex and without edges of zero length, such as the one at the repeated closing vertex. The stretch of an edge `e` that lies beside an edge `o` is the set of points on `e` that

- are at most 20 m from the infinite line through `o`, and
- project onto `o` itself, between its two ends (inclusive).

It is one interval, found by clipping `e` twice. It is empty when the two edges are more than 30° from parallel, `|cos| < 0.8660254`.

For each pair `i < j`:

1. Skip the pair unless the bounding boxes overlap after allowing 20 m of slack on each axis.
2. For each edge of district `i`, take the union of its stretches beside the edges of district `j`, and add up the lengths. Stop at 40 m: the districts are adjacent.
3. If the total stays below 40 m, do the same with `i` and `j` swapped, so that the result doesn't depend on the file order.
4. If adjacent, add a border to each district with the other's name and slug, and the bearing from its own centroid to the other's.

Finally sort each district's borders by name (ordinal).

Why the length: Carto traces each boundary separately, so a shared border can have its vertices in different places on each side, and a long straight one may have no two vertices near each other. Why 30° and 40 m: an edge that leaves the other boundary at 30° or more is out of tolerance after at most 20 / sin 30° = 40 m, so districts that only touch at a corner don't count.

Keep it fast for dozens of districts with hundreds of vertices each. Compare only the edges whose box is within 20 m of the other district's box, and keep each district's edges sorted by their smallest x, so that for each edge only a short run of the other list has to be looked at.

### Buildings in districts

For each named building, take the first district in parse order whose bounding box contains the centroid (inclusive) and whose polygon contains it. Set `DistrictSlug` and add the building to that district. Then sort each district's buildings by name (ordinal).

`PointInPolygon` is standard ray casting over the vertex list with `j` trailing `i`. Fewer than 3 vertices gives false. An edge that touches a null vertex is skipped. The crossing test, with `a = verts[i]` and `b = verts[j]`:

```
(a.y > y) != (b.y > y)  &&  x < (b.x − a.x)·(y − a.y) / (b.y − a.y + double.Epsilon) + a.x
```

### Footprint

- With map tiles: the union of their boxes, `TileCount`, and `UnlockedCount`.
- Otherwise with districts: the union of their boxes, with both counts 0.
- Otherwise an empty `Footprint` with `HasGeometry = false`.

`WidthM` and `HeightM` are the box size. All tiles count, not only unlocked ones.

### Road centroid and intersections

`RoadGroupCentroid` is the mean of every non-null vertex of every segment in the group, or `(0, 0, false)` when there are none. A segment that closes on itself, such as a roundabout, counts its repeated vertex once.

`ComputeIntersections`:

1. For each road with a non-blank name and a non-empty centreline, take its first and last vertex, skipping nulls.
2. Put each into the grid cell `(floor(x / cellSizeM), floor(y / cellSizeM))`. A cell accumulates the sum of positions, the count, and the set of distinct names (ordinal).
3. Every cell with at least 2 distinct names is an intersection. Its position is the mean of the endpoints in the cell, `Quadrant` comes from that position, and `RoadNames` is sorted (ordinal).
4. Sort by quadrant (ordinal), then `Y` descending, then `X` ascending.

Endpoints only, because the game's road graph is made of edges that end at junctions.

## Building classes

`ClassifyBuildingForMap` decides the colour group for `map.png`. Split `category` on commas and trim to get its flags, and compare whole flags, because `Parking` is not `Park`. All comparisons ignore case. First match wins.

1. The flags contain `Public` but not `Property`. `Public` need not come first: `Extension`, `Construction` and `Destroyed` precede it, and don't change what the building is. A zoned building (`Property`) with a service flag keeps its zone colour. Test for these flags in order:

   | Flag | Class |
   |---|---|
   | `Fire` | `ServiceFire` |
   | `Police` | `ServicePolice` |
   | `Health` or `Mortuary` | `ServiceHealth` |
   | `Education` | `ServiceEducation` |
   | `Power` | `ServicePower` |
   | `Water` or `Sewage` | `ServiceWater` |
   | `Park` | `ServicePark` |
   | `Transportation` | `ServiceTransport` |
   | anything else, such as `Parking` | `ServiceOther` |

2. The flags contain `Decoration`: `Decoration`.
3. The flags contain `Extractor`, or `objectType` is exactly `Extractor` or `Landfill`: `Industrial`. The extractor's own building comes as `Object` = `Building` with that category.
4. `TryClassifyZoning(zoning)` succeeds: that class.
5. Name contains one of these:

   | Anywhere | As a whole word | Class |
   |---|---|---|
   | `housing`, `residential`, `apartment` | `rent(s)`, `rental(s)`, `dorm(s)`, `dormitory`, `dormitories` | `Residential` |
   | | `office(s)` | `Office` |
   | `business`, `retail`, `commercial` | `shop(s)`, `workshop(s)`; `store(s)`, also with `book` or `drug` in front; `market(s)`, also with `super`, `hyper` or `mini` in front | `Commercial` |
   | `industr`, `warehouse`, `composite`, `refinery`, `quarry`, `forestry` | `factory`, `factories`, `products`, `plant(s)`, `mine(s)`, `farm(s)`, `farming`, `farmland`; `mill(s)`, also with `saw`, `steel`, `paper` or `wind` in front | `Industrial` |

   The short words turn up inside unrelated names: `rent` in Brentwood, `mill` in Miller, `market` in Newmarket. The long ones only ever mean the use, and matching them anywhere also catches asset names that run words together.

6. `resident > 0`: `Residential`. Else `employee > 0`: `Commercial`. Else `Other`.

`TryClassifyZoning` splits on commas and trims. For each non-empty part it tests for `Residential`, `Office`, `Commercial`, `Industrial` in that order, and the first part that matches decides. Null, blank, `None` and unknown values return false with `Other`.

Zoning is authoritative. Steps 5 and 6 exist for Carto builds that omit it and for buildings outside any zone.

## Raster summaries

Pixels are described in [12](12-raster-and-map-image.md). In a depth grid, land is NoData and water is a positive depth in metres.

### Elevation

Over all pixels that are not NoData: minimum, maximum, mean, and population standard deviation (divide by the count). Return null when every pixel is NoData.

- `Pixels` is the count of valid pixels.
- `HighQuadrant` and `LowQuadrant` are the quadrants of the first pixel, in row-major order, holding the maximum and minimum.
- `Reading = ClassifyTerrain(stdev, max − min, mean)`.

Heights are measured from the map's own floor rather than sea level, because Carto drops the lower bound. Only the variation is meaningful.

`ClassifyTerrain` ignores `mean`:

| Standard deviation | Label |
|---|---|
| below 30 | `Mostly flat` |
| below 70 | `Gently rolling` |
| below 150 | `Hilly` |
| 150 and above | `Rugged / mountainous` |

For the first two labels only, append `, with a localized high point` when `stdev > 0` and `relief > 5 * stdev`. Always end with `.`.

### Water

A pixel is water when it is not NoData and is greater than 0. Assign each pixel to a quadrant as in `QuadrantOf`, indexed `[NW, NE, SW, SE]`.

| Field | Value |
|---|---|
| `Pixels` | width × height |
| `Min` | 0 |
| `Max` | deepest water pixel, or 0 |
| `Mean` | mean depth of water pixels, or 0 |
| `WaterCells` | number of water pixels |
| `PercentWater` | 100 × water ÷ all pixels |
| `WaterQuadrantPercent[q]` | 100 × water in q ÷ pixels in q |
| `CoastlineCells` | water pixels with at least one of the 4 direct neighbours that is land or off the grid |
| `CoastlineQuadrantPercent[q]` | 100 × coastline pixels in q ÷ all coastline pixels |
| `CoastlineLengthM` | coastline pixels × metres per pixel |
| `ShorelineRatio` | `coastline / (2 × sqrt(water × π))`, or 0 without water. The divisor is the circumference of a circle with the same area, so a round lake gives about 1 |
| `HighQuadrant` | quadrant of the first deepest pixel, null without water |
| `LowQuadrant`, `StdDev` | left at null and 0 |
| `Reading` | `ClassifyWater(PercentWater, WaterQuadrantPercent, ShorelineRatio)` |

Any division by zero yields 0. Metres per pixel is the mean of `ScaleX` and `ScaleY` when both are positive, else whichever is positive, else 0, in which case the length is unknown and is not printed. Water touching the map edge counts as coastline. The result is never null.

`ClassifyWater` returns `Essentially landlocked.` when `percent < 1`. Otherwise:

`{magnitude} — {shape}, {location}.`

Magnitude and shape, where *fragmented* means `complexity > 2`:

| `percent` | Magnitude | Shape, fragmented | Shape, smooth |
|---|---|---|---|
| below 10 | `Modest water` | `small scattered water features` | `minor water feature` |
| below 25 | `Significant water` | `rivers and scattered ponds` | `river or modest lake` |
| below 50 | `Heavy water` | `river system threaded with lakes` | `major lake or coastline` |
| 50 and above | `Water-dominated map` | `archipelago or island chain` | `open sea or vast single body` |

Location: count the quadrants with at least 10% water. Q is the label of the wettest quadrant, the first in `NW, NE, SW, SE` order on a tie.

| Quadrants at 10% or more | Condition | Location |
|---|---|---|
| 2 | | `split between two sides` |
| 3 or 4 | wettest − driest < 15 | `evenly across the map` |
| 3 or 4 | otherwise | `weighted to the {Q}` |
| 0 or 1 | wettest > the other three together | `concentrated in the {Q}` |
| 0 or 1 | exactly two quadrants above a third of the sum of all four | `split between two sides` |
| 0 or 1 | driest ≥ half of the wettest | `evenly across the map` |
| 0 or 1 | otherwise | `weighted to the {Q}` |

The first matching row counts. With little water the point spread is small whatever the pattern, so there the quadrants are compared with each other.

## Markdown output

Conventions for the templates below:

- `{value:F2}` means the .NET format string with the invariant culture. `N0` and `N2` use thousands separators.
- `{utc}` is `DateTime.UtcNow` as `yyyy-MM-ddTHH:mm:ssZ`.
- Special characters: `→` U+2192, `—` U+2014, `×` U+00D7, `²` U+00B2, `↔` U+2194, `≈` U+2248.
- Blank lines are exactly as shown. A section marked optional is left out along with its heading and trailing blank line.

### districts/&lt;slug&gt;.md

```markdown
# {Name}

| | Value |
|---|---|
| Slug | `{Slug}` |
| Centroid | ({CentroidX:F2}, {CentroidY:F2}) |
| Bounding box | ({MinX:F2}, {MinY:F2}) → ({MaxX:F2}, {MaxY:F2}) |
| Area | {AreaM2:N0} m² |
| Carto {key} | {value:N2} |

## Borders

- **{border name}** (`{border slug}`) — to the {direction}

## Named buildings

- **{building name}** (× {count}) — {category} ({employees:N0} employees, {residents:N0} residents)
```

- One `Carto {key}` row per numeric property, sorted by key (ordinal).
- No borders: `- (no adjacent districts detected)`.
- No buildings: `- (none in this district)`.
- Buildings are grouped by exact name, sorted by name (ordinal). ` (× {count})` appears only when the count is above 1. The category is that of the group's first building; omit ` — {category}` when it is null or empty. Employees and residents are sums of the `Employee` and `Resident` properties. Print only sums above 0, joined with `, `, and drop the parentheses when both are absent.

Example lines:

```markdown
| Area | 881,819 m² |
| Carto Employee | 1,286.00 |

- **The North Yards** (`the-north-yards`) — to the north-west

- **Brennan Antiques** — Property
- **Low Density Offices** (× 15) — Property (220 employees)
- **NA Mixed Housing** (× 16) — Property (398 employees, 1,074 residents)
```

### index.md

```markdown
# City spatial index

_Generated by CityStoryMod at {utc} from Carto's GeoJSON output._

Per-district detail lives at `processed/districts/<slug>.md`. Road network detail (when present) lives at `processed/roads.md`. Read this file once per session for the lay of the land, drill into individual chunks as needed.

## Map footprint

- Map tiles: {TileCount} total, {UnlockedCount} unlocked
- Footprint: ({MinX:F0}, {MinY:F0}) → ({MaxX:F0}, {MaxY:F0}) — {WidthM/1000:F2} km × {HeightM/1000:F2} km

## Districts

| District | Slug | Area (m²) | Centroid |
|---|---|---|---|
| {Name} | `{Slug}` | {AreaM2:N0} | ({CentroidX:F2}, {CentroidY:F2}) |

## Adjacency

- **{Name}** ↔ {border name} ({direction}), {border name} ({direction})

## Road network

{segments} segment(s) total, {named} named. Combined length {sum/1000:F2} km. See `processed/roads.md` for detail.

## Terrain

Elevation ranges across {Max−Min} m on a {Width}×{Height} grid (mean {Mean:F0} m). See `processed/elevation.md` for the full breakdown.

## Water

{WaterCells:N0} water cell(s) — {PercentWater:F1}% of the map. Maximum depth {Max} m. Shoreline ≈ {CoastlineLengthM/1000:F1} km (complexity {ShorelineRatio:F1}). See `processed/water.md` for detail.

## Named buildings

{total} named building(s) total — {assigned} in a district, {unassigned} on un-districted land.

### Outside any district

- **{name}** (× {count}) — {category}{location}
```

Rules:

| Section | Rule |
|---|---|
| Map footprint | optional: only when the footprint is non-null and `HasGeometry` |
| Districts | sorted by name (ordinal); with none, print `- (none detected)` instead of the table |
| Adjacency | districts sorted by name, skipping those with no borders; if no line was printed, print `- (no adjacencies detected — districts may be disconnected or geometry too sparse)` |
| Road network | optional: only with at least one road; `named` counts segments with a non-blank name |
| Terrain, Water | optional: only when that summary is non-null |
| Water | the ` Shoreline ≈ …` sentence appears only when `CoastlineLengthM > 0` |
| Outside any district | optional: only when `unassigned > 0`; it ends the file with no trailing blank line |

Outside-district bullets are grouped by exact name and sorted (ordinal). The category is the first non-empty one in the group; omit ` — {category}` when there is none. ` (× {count})` appears only above 1. `{location}` is one of:

- ` in the {Q}` for a single building, or when all of them share a quadrant.
- ` scattered ({Q} × {n}, {Q} × {n})` otherwise, with quadrants sorted (ordinal).

```markdown
- **Castle Ruins** — Decoration in the SE
- **Cairn 03** (× 3) — Decoration scattered (NE × 1, SE × 2)
- **Stone Monument 02** (× 4) — Decoration in the NW
```

### elevation.md

```markdown
# Terrain elevation

_From Carto's `Elevation.tif` ({Width}×{Height})._

**{Reading}** Stdev {StdDev:F0} m on a {Max−Min} m total range. Highest ground in the {HighQuadrant}; lowest in the {LowQuadrant}.

- Range: {Min} m to {Max} m above the map's floor
- Mean: {Mean:F0} m, stdev: {StdDev:F0} m
```

The `Highest ground` sentence appears only when both quadrants are known and differ.

### water.md

```markdown
# Water bodies

_From Carto's `Depth.tif` ({Width}×{Height})._

**{Reading}** {PercentWater:F0}% of the map is water. Deepest water in the {HighQuadrant} ({Max} m). Approximate shoreline {CoastlineLengthM/1000:F1} km.

Per-quadrant water coverage:
- NW: {:F0}%
- NE: {:F0}%
- SW: {:F0}%
- SE: {:F0}%

Coastline:
- Cells on the water-land boundary: {CoastlineCells:N0}
- Approximate length: {CoastlineLengthM/1000:F1} km
- Shoreline complexity index: {ShorelineRatio:F1} (~1 = round basin, > 2 = fragmented / archipelago)
- Distribution: NW {:F0}%, NE {:F0}%, SW {:F0}%, SE {:F0}%

- Water cells: {WaterCells:N0} of {Pixels:N0} ({PercentWater:F1}%)
- Max depth: {Max} m, mean depth (water cells): {Mean:F0} m
```

- `Deepest water` needs water and a known quadrant. `Approximate shoreline` and `Approximate length` need `CoastlineLengthM > 0`.
- The per-quadrant and distribution blocks need their arrays to be non-null with length 4.
- The whole `Coastline:` block needs `CoastlineCells > 0`. The last two bullets need `WaterCells > 0`.

### roads.md

```markdown
# Road network

_Generated by CityStoryMod at {utc} from Carto's `Network_Centerline.json`._

## Summary

- {segments} segment(s), combined length {sum/1000:F2} km
- {Object}: {count} segment(s), {sum/1000:F2} km

## Named roads

- **{name}** — {Object}, {Category}, {sum/1000:F2} km, {count} segments, centered ({x:F0}, {y:F0}) in the {Q}

## Intersections of named roads

_Approximate junctions where two or more named roads converge (50 m buckets on segment endpoints). Use to anchor 'near the interchange at X' questions._

- **{Q}** at ({X:F0}, {Y:F0}) — {road} × {road}
```

- One summary line per `Object` value, with `Unknown` for null or empty, sorted by total length descending.
- Named roads are grouped by exact name and sorted (ordinal). The parts after the dash are joined with `, `; drop those that don't apply. `Object` and `Category` are the first non-empty value in the group, `{count} segments` appears only above 1, and `centered …` only when the group has geometry.
- No named roads: `- (none — the city has no player-named roads yet)`.
- The intersections section is optional: only when there is at least one.

```markdown
- **Grove Highway** — Road, Highway, 17.44 km, 100 segments, centered (4333, 720) in the NE
- **Pine Street** — Road, Medium, 0.17 km, centered (-1196, 1024) in the NW

- **NE** at (174, 4975) — Grove Highway × Hillside Highway × King Highway
```

## roads.svg

A road diagram for the player. `RenderRoadsSvg` returns null when the road list is null or empty, when no extent can be found, or when the extent has zero width or height.

**Extent:** the footprint when it has geometry. Otherwise the box around every road vertex and every district's bounding box. `districts` and `footprint` may be null.

**Frame:** content is 1200 px wide with 24 px padding. `scale = 1200 / worldWidth`, image width 1248, image height `worldHeight * scale + 48`. North is up:

```
SX(x) = 24 + (x − minX)·scale        SY(y) = 24 + (maxY − y)·scale
```

Coordinates print as `F1`, image sizes as `F0`, invariant culture. A *highway* is a road group in which any segment's `Category` contains `Highway`, ignoring case.

```xml
<?xml version="1.0" encoding="UTF-8"?>
<svg xmlns="http://www.w3.org/2000/svg" width="{W}" height="{H}" viewBox="0 0 {W} {H}" font-family="sans-serif">
  <rect width="100%" height="100%" fill="#f7f7f2"/>
  <g id="districts" fill="#dde6dd" stroke="#a8b8a8" stroke-width="0.5" opacity="0.6">
    <polygon points="x,y x,y …"/>
  </g>
  <g id="unnamed-roads" stroke="#b8b8b8" stroke-width="0.6" fill="none" stroke-linecap="round">
    <polyline points="x,y x,y …"/>
  </g>
  <g id="named-roads" fill="none" stroke-linecap="round">
    <g stroke="{colour}" stroke-width="{2.4 highway, else 1.4}">
    <polyline points="x,y x,y …"/>
    </g>
  </g>
  <g id="intersections" fill="#111" stroke="white" stroke-width="1.2">
    <circle cx="{x}" cy="{y}" r="3.5"/>
  </g>
  <g id="labels" font-size="11" fill="#222" stroke="white" stroke-width="3" paint-order="stroke fill" text-anchor="middle">
    <text x="{x}" y="{y}">{escaped name}</text>
  </g>
  <g id="north" transform="translate(1212 24)" fill="#222" stroke="#222" stroke-width="1.2">
    <line x1="0" y1="6" x2="0" y2="24" stroke-linecap="round"/>
    <polygon points="-5,6 5,6 0,-2" stroke="none"/>
    <text x="0" y="36" font-size="12" text-anchor="middle" stroke="none">N</text>
  </g>
</svg>
```

- The `districts` group appears only with districts, the `intersections` group only with intersections. The other groups are always present.
- Roads with fewer than 2 vertices are not drawn.
- Named roads are grouped by name, sorted (ordinal), and take colours by index, wrapping: `#d55e00`, `#0072b2`, `#009e73`, `#cc79a7`, `#e69f00`, `#56b4e9`, `#f0e442`, `#000000`.
- Text is escaped for `&`, `<`, `>`, `"` and `'` (`&apos;`).

**Labels.** Candidates are highways, plus other named roads with a total length of at least 500 m. Order them highways first, then by total length descending; ties keep the name order. Place each at its group centroid, skipping groups without geometry, until 18 are placed. Skip a label whose box overlaps one already placed. The box is centred on the label, with half-width `name.Length * 6 / 2 + 2` and half-height `14 / 2 + 2`, and overlap is a strict inequality on both axes. A skipped label loses only its text, not its line.

## Acceptance

Fixtures use degrees, so 0.001° is 111.32 m. *S* is two 0.001° squares side by side along x, both starting at y = 0: `Old Halverson` (Resident 1500, Employee 320) with its ring listed from (0, 0), and `Riverside` (Resident 2200) with its ring listed from (0.001, 0). A `MapTile` feature sits elsewhere.

| Call | Expected |
|---|---|
| `ParseDistricts(S)` | 2 districts; slug `old-halverson`; box 0 to 111.32 m; area 111.32²; centroid at 0.5 × 111.32 on both axes |
| its `CartoProperties` | `Resident` 1500, `Employee` 320, no `Name` or `Object` |
| `RecenterCoordinates(districts, [])` | the two centroids sum to 0 on each axis; polygons and buildings shift too |
| `RecenterCoordinates` with a full set of map tiles, regular or of mixed sizes | the footprint is symmetric around (0, 0), and `MapCoords` turns a road vertex back into the game position it came from |
| `RoadGroupCentroid` of a closed square line | its middle |
| `ComputeAdjacency(S)` | Halverson borders Riverside to the `east`, and the reverse is `west` |
| Two squares touching at one corner, also when it is the first vertex of the first square | no borders |
| A square standing on the middle of another's side with one corner | no borders |
| A 600 m side on the same line as a 2000 m side, nearest corners 700 m apart | borders |
| Parallel sides 15 m apart; 25 m apart | borders; none |
| Two squares sharing 60 m of a side; 30 m | borders; none |
| Two borders made of 12 m edges with their vertices in different places | borders |
| Each of the above with the districts in the other file order | the same |
| Three districts with the slug `old-town` and one named `Old Town 2`, in any file order | from west to east `old-town`, `old-town-3`, `old-town-4`; the fourth keeps `old-town-2` |
| `Process` with two adjoining districts named `Old Town` | `old-town.md` and `old-town-2.md`, each with its own area, and the index lists each area with its slug |
| `Process` again after both rasters are gone | `elevation.md`, `water.md` and `map.png` are deleted |
| `BearingLabel` from (0,0) to (10,0), (0,10), (−10,0), (0,−10) | `east`, `north`, `west`, `south` |
| `BearingLabel` to (10,10), (−10,10), (−10,−10), (10,−10) | `north-east`, `north-west`, `south-west`, `south-east` |
| `BearingLabel(5,5,5,5)` | `adjacent` |
| `PointInPolygon` on the square 0..10 | (5,5) true; (10,5), (−1,5), (5,−1) false |
| A building with an empty name | dropped by `ParseNamedBuildings` |
| A building with category `None` and 20 employees | `- **Quiet Library** (20 employees)` in the district, `- **Quiet Library** in the NE` in the index |
| A road with category `None` | `- **Bridge Boulevard** — Road, 1.50 km` … |
| Three `Low Density Offices` with 12, 16 and 20 employees | one bullet, `**Low Density Offices** (× 3)`, `48 employees` |
| Seven `Cairn 01` outside districts | one bullet, `**Cairn 01** (× 7)` |
| Two `Cairn` at (100,200) and (150,250), category `Decoration` | `**Cairn** (× 2) — Decoration in the NE` |
| One building in each of NW and SE with the same name | `… (× 2) — Decoration scattered (` … |
| Map tiles spanning 0.010° × 0.005°, one unlocked | `TileCount` 2, `UnlockedCount` 1, 1113.2 m × 556.6 m |
| Two segments of `Riverside Highway` at 250 m, one unnamed at 110 m | `3 segment(s)`, `**Riverside Highway**`, `0.50 km`, `2 segments`; index says `3 segment(s) total, 2 named` |
| Two roads with different names sharing an endpoint | exactly 1 intersection listing both names, separated by ` × ` |
| Two segments of the same road sharing an endpoint | no intersection, and no section in `roads.md` |

`ClassifyTerrain(stdev, relief, mean)`:

| Input | Output |
|---|---|
| 28, 191, 96 | `Mostly flat, with a localized high point.` |
| 50, 300, 100 | `Gently rolling, with a localized high point.` |
| 15, 60, 30 | `Mostly flat.` |
| 50, 200, 100 | `Gently rolling.` |
| 100, 600, 200 | `Hilly.` |
| 200, 1500, 500 | `Rugged / mountainous.` |

`ClassifyWater(percent, [NW, NE, SW, SE], complexity)`:

| Input | Output |
|---|---|
| 0.5, [0,0,0,0], 0 | `Essentially landlocked.` |
| 60, [61,55,69,56], 5.7 | `Water-dominated map — archipelago or island chain, evenly across the map.` |
| 31, [24,21,35,46], 5.6 | `Heavy water — river system threaded with lakes, weighted to the SE.` |
| 30, [28,30,32,30], 2.0 | `Heavy water — major lake or coastline, evenly across the map.` |
| 30, [28,30,32,30], 2.1 | `Heavy water — river system threaded with lakes, evenly across the map.` |
| 30, [0,0,0,60], 1.0 | `Heavy water — major lake or coastline, concentrated in the SE.` |
| 70, [68,72,70,70], 1.2 | `Water-dominated map — open sea or vast single body, evenly across the map.` |
| any low coverage, [4,4,4,4] or [9,11,9,9] | … `, evenly across the map.` |
| any low coverage, [1,9,2,1] | … `, concentrated in the NE.` |
| any low coverage, [8,7,1,0] | … `, split between two sides.` |
| any low coverage, [0,7,5,4] | … `, weighted to the NE.` |

Water summaries, through `TryProcessWater` on a synthetic `Depth.tif`:

| Grid | Expected |
|---|---|
| 6×6 land with a 2×2 lake inside, 10 m per pixel | 4 water cells, 4 coastline cells, 40 m |
| 4×4 all water | 16 water cells, 12 coastline cells |
| 10×10 with a centred 6×6 lake | 36 water cells, 20 coastline cells, ratio about 0.94 |
| 200×200 with a round lake of radius 80 | ratio between 0.85 and 1.05 |

`QuadrantOf` on a 4×4 grid: 0 → `NW`, 3 → `NE`, 12 → `SW`, 15 → `SE`, −1 → null.

`ClassifyBuildingForMap(name, category, objectType, resident, employee[, zoning])`:

| Input | Class |
|---|---|
| `Medical Clinic`, `Public, Health`, `Building`, 0, 26 | `ServiceHealth` |
| `Sewage Outlet`, `Public, Sewage`, `Building`, 0, 0 | `ServiceWater` |
| `Cargo Terminal`, `Public, Transportation`, `Building`, 0, 32 | `ServiceTransport` |
| `Radio Mast`, `Public, Communication`, `Building`, 0, 10 | `ServiceOther` |
| `Small Parking Lot`, `Public, Parking`, `Building`, 0, 0 | `ServiceOther` |
| `Harbor Park`, `Public, Park, Parking`, `Building`, 0, 0 | `ServicePark` |
| `Extra Wing`, `Extension, Public, Education`, `Building`, 0, 0 | `ServiceEducation` |
| `New Clinic`, `Construction, Public, Health`, `Building`, 0, 0 | `ServiceHealth` |
| `NA Mixed Housing`, `Property, Public, Police`, `Building`, 40, 6 | `Residential` |
| `Cairn 03`, `Decoration`, `Building`, 0, 0 | `Decoration` |
| `NA Mixed Housing`, `Property`, `Building`, 36, 13 | `Residential` |
| `Low Density Offices`, `Property`, `Building`, 0, 16 | `Office` |
| `Crossing Mill 1`, `Property`, `Building`, 0, 9 | `Industrial` |
| `Hayloft Steakhouse`, `Property`, `Building`, 0, 14 | `Commercial` |
| `Brennan Antiques`, `Property`, `Building`, 0, 0 | `Other` |
| `Oil Field`, `Property`, `Extractor`, 0, 20 | `Industrial` |
| `Oil Rig 02`, `Extractor`, `Building`, 0, 0 | `Industrial` |
| `Brentwood Grill`, `Property`, `Building`, 0, 8 | `Commercial` |
| `Miller Place`, `Newmarket Terrace` or `Jasmine Court`, `Property`, `Building`, 6, 0 | `Residential` |
| `Valley Sawmill`, `Property`, `Building`, 0, 0 | `Industrial` |
| `Hayloft Steakhouse`, `Property`, `Building`, 0, 14, `Office` | `Office` |
| `Hayloft Steakhouse`, `Property`, `Building`, 20, 5, `Commercial, Residential` | `Commercial` |
| `NA Low Density Housing`, `Property`, `Building`, 3, 0, `None` | `Residential` |

With a current culture that uses other group, decimal and minus signs, every markdown file and `roads.svg` come out unchanged.

`roads.svg`: starts with `<?xml`. An empty road list gives null, and so does a single horizontal road with no footprint. An 80 m `Tiny Roundabout` gets no label. Of two highways crossing at the same centroid, exactly one is labelled. `A & B <Road>` appears as `A &amp; B &lt;Road&gt;`.

## Known issues

- **A spread-out junction can be split or missed.** `ComputeIntersections` counts endpoints per fixed 50 m cell. Segments that meet in one node always share a cell. At an interchange or between split carriageways the ends are metres apart, and when a cell border runs between them the junction is listed twice, each time with part of its roads, or not at all.
