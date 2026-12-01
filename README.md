# PaveMetric

**PaveMetric** is a Windows desktop application for the objective assessment of road surface condition using photogrammetric methods. It transforms perspective pavement photographs into rectified top-down views, enabling precise measurement and classification of surface defects.

The software was developed at the **University of Sopron, Institute of Geomatics and Civil Engineering** (*Soproni Egyetem, Geomatikai és Kultúrmérnöki Intézet*).

---

## Background

The methodology implemented in PaveMetric was first published in 2013 in *Útügyi Lapok*, a Hungarian road engineering journal:

> **Markó G. & Primusz P.** (2013): *Útburkolatok felületi állapotának objektív minősítése fotogrammetriai eljárással* [Objective assessment of road surface condition by photogrammetric methods]. *Útügyi Lapok*, 2013. június.  
> https://utugyilapok.hu/2013/06/utburkolatok-feluleti-allapotanak-objektiv-minositese-fotogrammetriai-eljarassal/

The paper describes a field and office workflow for recording surface defects on asphalt-paved roads. Photographs are taken from eye level at marked stations along the road, then processed in software to derive the exact location and total area of each defect type. Field measurements of approximately 10 m sections yield an accuracy sufficient for repair planning and cost estimation.

---

## Key Features

- **Perspective correction** — calibrate each photo using road edge lines and near/far reference markers to map image pixels to real-world pavement coordinates
- **Rectified top-down view** — toggle between the original perspective image and a corrected overhead projection
- **Defect marking** — draw axis-aligned rectangles over surface defects; each defect belongs to a configurable type layer
- **Configurable defect types** — add, remove, rename, and recolour defect layers at runtime via the type editor toolbox
- **Snap grid** — cursor snaps to a sub-grid aligned to the drawn measurement grid for accurate boundary placement
- **Section navigation** — browse a folder of sequential `.jpg` photos organised by chainage
- **Export** — defect summaries as `.txt` reports and rendered defect overlays into an `Errors` output folder
- **Project files** — save and reopen work as `.ppr` (PaveMetric Project) files
- **Undo / Redo** — full edit history with `Ctrl+Z` / `Ctrl+Y`

---

## Supported Defect Types

| Code | English name | Hungarian name |
|-----:|---|---|
| 10 | Map crack | Hálós repedés |
| 11 | Alligator crack | Hálós repedés deformációval |
| 12 | Longitudinal crack | Hosszirányú repedés |
| 13 | Cross crack | Keresztirányú repedés |
| 14 | Pothole | Kátyú |
| 15 | Filled pothole | Kitöltött kátyú |
| 16 | Surface peel-off | Felületi hámlás |
| 17 | Surface perspiration | Izzadás |

The type list is fully configurable in the running application; new types can be added and existing ones deleted or renamed.

---

## Requirements

- Windows 10 or later
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)
- Visual Studio 2022 (recommended) with the **.NET desktop development** workload, or the .NET CLI

---

## Build

Open the solution in Visual Studio:

```
source/PaveMetric.sln
```

Or build from the command line:

```powershell
dotnet build source\PaveMetric.sln -c Release
```

Run the geometry regression tests:

```powershell
dotnet run --project source\PaveMetric.GeometryTests\PaveMetric.GeometryTests.csproj -c Release
```

The built executable is placed under:

```
source/PaveMetric.WinForm/bin/Release/net8.0-windows/
```

### Measurement accuracy

**Mérések › Szélesség kalibrálása (mm)** sets pavement width from a known transverse reference, entered in
millimetres. Normalize first, then select two distinct points within the same road
cross-section. Width is inferred from the local corrected lateral fraction, rather
than a pixel scale taken at the far boundary. Longitudinal and diagonal references
are not supported for width calibration.

Curved-edge rectification fits a metric pavement plane using constant-width offset
edges and the known centerline length. Stationing follows centerline arc length;
defect areas include the different scales on the inner and outer sides of a bend.
If the fit is incompatible, the Normalize button shows a warning and the original
approximation remains available. Older project files retain their original model
until the photo is explicitly normalized again. Passing coordinate round-trip tests
does not establish physical measurement accuracy. See
[the measurement audit](docs/measurement-audit.md) for independent tests and limits.

Re-normalizing automatically reprojects existing defects while preserving their
photo outlines. The outlines are saved in the project and used for selection,
editing, overlays and physical area calculations. Normalization supports Undo/Redo;
if a defect cannot be mapped, the geometry and defects are left unchanged.

In the left palette, **Fotóhoz kötött körvonal** keeps the marked pixels when
the grid changes. Drag for a rectangle, or click vertices and press Enter
(or double-click) to close a traced outline. Backspace removes the last vertex
and Escape cancels. **Szelvényhez kötött sáv** keeps the station values and
lateral offsets in metres, measured from the road centreline. Selecting an
existing defect displays its own mode. Switching it to a road band uses its
current road-coordinate bounding rectangle. Ctrl+Z restores the original outline.
Legacy hand annotations open in photo mode. Imported FRODO intervals use road mode.

The four boundaries can be marked in any order. For each pavement edge, click
two points in either direction. Escape cancels the unfinished edge. After a
boundary or dimension change, normalize again to enable measurement and the
top view. Switching photos keeps the draft for each section. Saving the project
also saves incomplete calibrations, including their dimension fields. Save As
retains the link to the photos when the project is saved in a different folder.

Run the independent synthetic camera audit:

```powershell
dotnet run --project source\PaveMetric.GeometryTests -- --measurement-audit
```

---

## Basic Workflow

1. **Import** a folder of `.jpg` pavement photos (`File › Import`).
2. **Select** a section from the section navigator.
3. **Set geometry** — enter the pavement width and section length.
4. **Calibrate** — mark the far distance, near distance, left edge, and right edge reference lines on the image.
5. **Normalize** — run perspective correction; toggle the top-down view with the *Felülnézet* toolbar button.
6. **Mark defects** — select a defect layer, then drag on the image to draw defect rectangles.
7. **Save** the project as a `.ppr` file.
8. **Export** — generate text reports or rendered defect images.

Use **Illesztéspróba** on a normalized photo to check the near or far station
mark, or either pavement edge. Pick several well-spaced points on the visible
feature. The grid is hidden while picking. The cross marks your point and the
circle marks the closest point on the calibrated boundary. The status bar gives
the latest distance, RMS and maximum in original photo pixels at any zoom.
The project saves each accepted point in source-image pixels with its original
distance. Picking the same boundary reloads its samples and recalculates the
RMS under the current calibration. Both RMS values refer to points still on
the current boundary span. Escape returns to editing.

In top view, selecting a defect identifies a preserved photo outline or a rectangle
aligned to the current grid. Switching views keeps the same defect selected.

The assessment menu (labelled with the current section state) sets the state,
flags a section or a selected defect with a note, and opens the review list.
The list pairs a flagged item or a defect extending more than 5 cm outside the
section with the preceding or following photograph. Double-click an entry to edit.
Existing projects open with their assessment awaiting confirmation.

The same menu opens **Repedés- és kátyújelöltek keresése…** for a normalized
photograph. It compares a rectified road image with independently switchable
masks for linear cracks, compact dark regions, and optional compact bright regions. The highlighted image can be saved as PNG.
These experimental, deterministic filters leave the assessment and exports untouched.

### Crack lengths and independent reference measurements

Open **Mérések › Repedéshossz (m)…** to measure a trace, or **Mérések › Kontrolltávolság (m)…** for a field reference. Click along the crack and press Enter to finish a line. **Új ág** attaches a branch to a selected line. At a common section boundary, continue into the adjacent photograph or link two existing lines after checking that they show the same crack. For marked areas, select a defect in the main view and choose **Kijelölt területi hiba kapcsolása…** to review matching candidates on both photos.

For a control measurement, enter an independently surveyed distance in metres and click its two endpoints. The signed difference is the image-derived distance minus the field distance, in centimetres. The project saves the original pixel locations and recalculates measurements with the accepted calibration. The TSV export lists individual lines, per-section lengths, crack totals and control measurements. Missing lengths indicate a pending calibration or points outside the measurable road.

**Összehasonlítás eredeti projekttel…** opens a second project for comparison. Photographs match by filename. Zoom and pan move both overlays together. The area comparison sums individual markings including overlaps.

### Defect editing shortcuts

| Action | Input |
|---|---|
| Draw defect rectangle | Drag on image (active layer selected) |
| Save project | `Ctrl+S` |
| Cancel drawing | `Escape` |
| Select defect | Click on a visible defect |
| Resize defect | Drag a corner handle |
| Delete selected defect | `Delete` |
| Undo | `Ctrl+Z` |
| Redo | `Ctrl+Y` or `Ctrl+Shift+Z` |

---

## Photo Naming Convention

Photos should be named after their starting chainage, for example:

```
0+120.jpg   →  section starting at chainage 0+120
0+130.jpg   →  next section
```

The `+` character is stripped when parsing the section value.
Folder import and project opening put photos in numeric section order. Both text
exports follow that order. The defect report records areas in m² to three decimal
places. For open or unconfirmed sections the report shows recorded positive areas and
leaves the other defect cells blank. Zeros and technology decisions require
an explicitly closed assessment and usable section dimensions.
Its pavement-area column still uses the entered dimensions. Both reports clip defect
footprints to the calibrated section. Overlapping marks of the same type count once
in that column. The technology thresholds use the combined footprint of all relevant
types, so a patch tagged with two types counts once toward the threshold.

---

## Repository Layout

```
.
├── README.md
└── source
    ├── PaveMetric.sln
    ├── PaveMetric.WinForm/          # Windows Forms application
    │   ├── PaveMetric.WinForm.csproj
    │   ├── MainForm.cs
    │   ├── DrawingArea.cs
    │   ├── PerspectiveCorrection.cs
    │   ├── Project.cs
    │   ├── ErrorLayerControl.cs
    │   ├── ErrorTypeToolbox.cs
    │   ├── Theme.cs
    │   └── Graphics/
    └── PaveMetric.GeometryTests/    # Geometry regression tests
        └── PaveMetric.GeometryTests.csproj
```

---

## Authors

| Role | Name | Affiliation |
|---|---|---|
| Original developer | **Markó Gergely** | Budapest University of Technology and Economics, Department of Highway and Railway Engineering |
| Current developer | **Primusz Péter** | University of Sopron, Institute of Geomatics and Civil Engineering |

---

## Institution

**Soproni Egyetem — Geomatikai és Kultúrmérnöki Intézet**  
University of Sopron — Institute of Geomatics and Civil Engineering  
https://uni-sopron.hu
