# ShaperCutDepth

A Windows desktop application for annotating SVG files with cutting depth information for [Shaper Tools](https://shapertools.com) CNC machines.

## What It Does

ShaperCutDepth lets you open an SVG design file, click on individual shapes, and assign cutting depths and cut types to each one. The annotations are saved back into the SVG as Shaper-compatible attributes (`shaper:cutDepth`, `shaper:cutType`), which Shaper's software reads when setting up machining parameters.

**Key features:**
- Load and display SVG files with interactive shape selection
- Assign cut depth (in inches or millimeters) to individual shapes
- Set cut type: outside, inside, online, pocket, or guide
- Real-time inch ↔ millimeter conversion
- Quick-pick buttons for common depths (1/8", 1/4", 1/2", 1"; 3mm, 6mm, 10mm, etc.)
- Sidebar list of all annotated shapes
- Save annotations directly back into the SVG

## Requirements

- Windows 10/11
- [.NET 8.0 Runtime](https://dotnet.microsoft.com/download/dotnet/8.0)

## Build & Run

```bash
dotnet build ShaperCutDepth.csproj
dotnet run
```

Or open `ShaperCutDepth.sln` in Visual Studio 2022 and press F5.

installer.iss is provided to create a Windows installer using [Inno Setup](https://jrsoftware.org/isdl.php). To create the installer, run `dotnet publish ShaperPlanner.csproj -c Release -r win-x64 --self-contained -p:PublishSingleFile=true 2>&1` from the root directory, open installer.iss in Inno Setup Compiler, then press Ctrl+F9. Run the installer created in Output/ to install ShaperPlanner. 

## Usage

1. **Open** an SVG file via `File > Open` or `Ctrl+O`
2. **Click** a shape in the canvas to select it
3. **Enter a depth** in the input box (or use a quick-pick button)
4. **Choose a cut type** (outside, inside, online, pocket, guide)
5. **Save** with `Ctrl+S` or `Ctrl+Shift+S` for Save As

**Navigation:** scroll to zoom, middle/right-click drag to pan.

## Tech Stack

- C# / .NET 8.0 (WPF, Windows-only)
- [SharpVectors.Reloaded](https://github.com/ElinamLLC/SharpVectors) for SVG rendering
- MVVM architecture with WPF data binding
