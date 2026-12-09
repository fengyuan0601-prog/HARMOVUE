# Maintenance-package checksum manifest

`MaintenanceManifest.ps1` generates and verifies the checksum manifest of a maintenance folder that holds a clone of this repository (default subfolder `源码`) next to release, validation and dependency archives. Git internals and build output (`<repo>/.git`, `src/bin`, `src/obj`, `artifacts`, `.cache`) are not hashed; the manifest records the repository HEAD commit and whether its working tree was clean. Verification lists every missing, extra and changed file and any repository mismatch, then exits 1 if there is any difference.

```powershell
# After a release, from the maintenance root (writes 文件校验清单.json; -Replace to overwrite):
powershell -NoProfile -ExecutionPolicy Bypass -File <repo>\tools\maintenance\MaintenanceManifest.ps1 -Mode Generate -Root . -Version 1.1.2 -Replace
# Before and after copying the folder to a backup location:
powershell -NoProfile -ExecutionPolicy Bypass -File <repo>\tools\maintenance\MaintenanceManifest.ps1 -Mode Verify -Root <backup root> -ReportPath <outside the root>\verify.json
```

Options: `-Manifest` (other manifest path), `-RepositoryPath` (repository subfolder), `-Exclude` (extra relative prefixes). Manifests written by the older `校验维护包.ps1` era can be verified too; their `.git` entries are ignored. The script only reads the folder and writes the manifest or report it is given.
