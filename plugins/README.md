# Plugins

Each folder in this directory should represent one Revit add-in product or prototype.

AutoCAD plugins and automation are maintained separately in [`autocad/`](../autocad/README.md).

Recommended plugin layout:

```text
plugin-name/
  README.md
  src/
  tests/
  docs/
  installer/
```

Start products here while they are experimental. Move mature products to separate repositories only when release, access, or support boundaries require it.

## Active products

- [lagarma/](lagarma/README.md) - standalone Revit 2021 pipe cutting, fittings and schedules with a 3D practice model.
- `truebim/` - modular Revit add-in platform. First module: sheet numbering.
- `vernadskogo/` - standalone Revit 2024 facade panel marking add-in with its own installer.
