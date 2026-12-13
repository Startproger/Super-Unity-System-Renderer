# SUSR

Super Unity System Renderer is a custom Scriptable Render Pipeline for Unity 6000.6.7f1. Tested on Windows with DirectX 12.

Copy Assets/SUSR and Assets/SUSR.meta into your project's Assets folder. In Unity select Tools → SUSR → Activate for current quality. Assign a material using the SUSR/Meridian shader to a mesh, and add a camera and directional light. Use a project with Linear color space.

## 0.1

Forward PBR renderer with up to eight local lights, a directional shadow map, HDR color, bloom, edge smoothing and contact shading.

## 0.2

Screen tiles and depth slices select relevant lights from up to 512 visible local sources. Adds directional shadow cascades, a local shadow atlas for point and spot lights, sunlight scattering, alpha blending and render scaling.
