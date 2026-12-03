# Build images

Build and push Bibliotheca images for AMD64 and ARM64 from a checkout. Use
PowerShell, a working Docker Buildx builder and registry credentials.

```powershell
./tools/build-images/build.ps1 -Registry registry.example.org/bibliotheca/ -App
```

Select `-App` for the integrated image, or `-Api`, `-Web` and
`-Playwright` for separate images. Pass `-RegistryHttp` only for an
explicitly HTTP registry. The original `./build.ps1` invocation is also
available. See the
[deployment guide](https://github.com/labsilva/bibliotheca/blob/development/docs/deployment.md#build-and-lifecycle).
