# Dahlquist (Physics Model)

Co-Simulation FMU imported via PowerSimBuilder's "Import Physics Model" dialog.

## Quick start (Python)

```python
from python_runtime.physics import load_manifest, FmuAdapter

# 1. Load the model manifest
manifest = load_manifest(r"C:\dev\PowerSimBuilder\user_physics_models\Dahlquist\model.yaml")

# 2. Instantiate the FMU adapter
fmu = FmuAdapter(manifest)

# 3. Set an input (if any)
# no inputs defined

# 4. Step forward 10 ms
fmu.step(0.01)

# 5. Read outputs
print(f"x = " + str(fmu.outputs['x']))

# 6. Cleanup
fmu.close()
```

## Interface

| Direction | Port | FMU variable | Unit |
|-----------|------|--------------|------|
| _(none)_ | | | |
| output | x | x | - |

## Timing
- Mode: `fixed_step`
- Internal dt: `0.001` s

## Source
- File: `source/*.fmu`
- License: (unspecified)
- URL: (none)

## Files in this directory
- `model.yaml` - manifest (edit to remap ports/parameters)
- `source/*.fmu` - the FMU archive
- `README.md` - this file

## Regenerate this README

After editing `model.yaml`, run:

```powershell
python -m python_runtime.physics.manifest "C:\dev\PowerSimBuilder\user_physics_models\Dahlquist\model.yaml" --write-readme
```
