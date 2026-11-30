# 3D rendering

> **Experimental.** `DotTui.Graphics.ThreeD` is marked `[Experimental("DOTTUI002")]` in this beta: its API may change without the notice the rest of the framework gets. Using it is a compile error until you opt in, with `<NoWarn>$(NoWarn);DOTTUI002</NoWarn>` in the project file or `#pragma warning disable DOTTUI002` in the file. See [Experimental packages](../installation.md#experimental-packages).

`DotTui.Graphics.ThreeD` is a software 3D rasterizer that renders a scene graph into a `PixelSurface`, which you then present through the same image-layer pipeline as any other pixel content (see [Images](images.md)). There is no GPU involved anywhere in the pipeline.

## Scope

dotTUI's 3D scope is meshes/OBJ, transforms, perspective/orthographic cameras, clipping, depth buffering, simple lighting, textures and wireframe, rendered in software. It does not include a GPU or game-engine backend, glTF, skeletal animation or physics. What is built to that scope is a software 3D rasterizer with homogeneous clipping, backface culling, depth buffer, perspective-correct interpolation, per-pixel lighting, texture sampling, and a from-scratch ear-clipping OBJ loader with asset-root sandboxing. If you need skeletal animation, physics, or a glTF pipeline, this isn't it - dotTUI's 3D support targets static or transform-animated meshes only.

## Scene graph

```csharp
public sealed class SceneNode
{
    public string? Name { get; init; }
    public Mesh? Mesh { get; set; }
    public Material Material { get; set; }
    public Matrix4x4 LocalTransform { get; set; }
    public bool Visible { get; set; }
    public SceneNode? Parent { get; }
    public IReadOnlyList<SceneNode> Children { get; }
    public void Add(SceneNode child);
}

public sealed class Scene
{
    public IReadOnlyList<SceneNode> Nodes { get; }
    public List<DirectionalLight> DirectionalLights { get; }
    public List<PointLight> PointLights { get; }
    public float AmbientIntensity { get; set; }
    public void Add(SceneNode node);
}
```

Nodes parent/child via `Add`, which rejects a cycle, a child that already has a parent (both `InvalidOperationException`) and a hierarchy exceeding 256 levels deep (`SceneDepthExceededException`, an `InvalidOperationException`) before it happens, by checking the child's own subtree height against the parent's depth. `Scene.Add` applies the same parent and depth checks to a root node. A node with no `Mesh` is still a valid transform-only pivot for its children.

`Vertex`, `Mesh`, `Material`, `Texture` and the two light records are the leaf data types:

```csharp
public readonly record struct Vertex(Vector3 Position, Vector3 Normal, Vector2 TextureCoordinate, Vector4 Color);
public sealed class Mesh { public IReadOnlyList<Vertex> Vertices { get; } public IReadOnlyList<int> Indices { get; } }
public sealed class Material
{
    public Vector4 Color { get; init; }
    public bool Transparent { get; init; }
    public float AlphaTest { get; init; }
    public Texture? Texture { get; init; }
    public TextureFilter TextureFilter { get; init; }
    public TextureWrap TextureWrap { get; init; }
    public bool Unlit { get; init; }
}

public sealed class Texture(PixelSurface surface) { public PixelSurface Surface { get; } }
public sealed record DirectionalLight(Vector3 Direction, Vector3 Color, float Intensity = 1);   // Direction is the way the light travels
public sealed record PointLight(Vector3 Position, Vector3 Color, float Intensity = 1);
```

`Material` defaults to a white colour, bilinear sampling, `Repeat` wrapping and lit shading; `Scene.AmbientIntensity` defaults to 0.1. `Mesh`'s constructor validates every index is in range and the index count is a multiple of 3: an indexed triangle mesh, nothing else.

## Cameras

```csharp
public sealed class Camera
{
    public Matrix4x4 View { get; set; }          // identity until assigned
    public Matrix4x4 Projection { get; set; }    // identity until assigned
    public float Near { get; init; } = 0.1f;
    public float Far { get; init; } = 1000;
    public Camera();                             // the default near/far
    public Camera(float near, float far);
}
```

`Camera` doesn't build the projection matrix itself - you assign `View`/`Projection` using `System.Numerics.Matrix4x4`'s own `CreatePerspectiveFieldOfView`/`CreateOrthographic` (or any matrix satisfying the clip-space convention below). The two-argument constructor rejects a non-finite or non-positive `near`, or a `far` not strictly greater than `near`.

## Transform and clip-space conventions

The renderer is explicit about its conventions, because getting them backwards silently flips or clips a whole scene: right-handed world space, row-vector transforms (`local * parent world`, then `world * view * projection`), and clip space where `-w ≤ x,y ≤ w` and `0 ≤ z ≤ w` - matching `Matrix4x4.CreatePerspectiveFieldOfView`/`CreateOrthographic`'s own depth range.

## The render pipeline

```csharp
public sealed class SoftwareRenderer3D
{
    public void Render(Scene scene, Camera camera, PixelSurface target, CancellationToken cancellationToken = default);
}
```

`Render` walks every visible node, and per triangle:

1. **Homogeneous clipping.** Six-plane Sutherland–Hodgman clipping (`NegX`/`PosX`/`NegY`/`PosY`/`Near`/`Far`) runs *before* perspective division, so a vertex with `w ≤ 0` never reaches a divide. A triangle crossing the near plane clips into a correct polygon fan, not a degenerate result.
2. **Perspective divide** into NDC.
3. **Backface culling**, evaluated in NDC on counter-clockwise front faces, before the screen-Y inversion applied when mapping to pixel space.
4. **Top-left-rule scanline rasterisation** against a reused `float[]` depth buffer, reset to `+infinity` and tested with strict less-than - the standard convention that avoids double-shading shared edges between adjacent triangles.
5. **Perspective-correct interpolation** of world position, normal, UV, and vertex colour, computed by carrying `1/w` through the barycentric weights (`InvW`, `WorldPosOverW`, `NormalOverW`, `UVOverW`, `ColorOverW`) rather than interpolating linearly in screen space.
6. **Shading** (`Shade`): unlit passes albedo straight through; lit accumulates `AmbientIntensity` plus every `DirectionalLight`/`PointLight`'s Lambertian (`N·L`) contribution, point lights attenuated by `1 / (1 + distance²)`.
7. **Texture sampling**, nearest or bilinear, with `Clamp` or `Repeat` wrapping, multiplied into albedo and alpha.
8. **Alpha test/blend**: a `Material.AlphaTest > 0` cutoff discards a shaded pixel below threshold (for opaque materials); `Material.Transparent` materials instead blend via the standard `srcA + dstA·(1-srcA)` over-compositing formula and skip the depth write.

Opaque and alpha-tested triangles rasterise first with depth writes enabled; transparent triangles are collected separately and sorted back-to-front by camera-space centroid depth before rasterizing without writing depth - a per-triangle painter's-algorithm approximation, not full order-independent transparency. Two intersecting transparent surfaces can still shade in the wrong order; that's a documented limit of the approach, not a bug.

Rendering checks `cancellationToken` every 256 triangles, not per-triangle, so cancellation is responsive without adding per-triangle overhead.

## Loading meshes from OBJ

```csharp
public sealed record ObjLoadOptions
{
    public required string AssetRoot { get; init; }
    public required Func<string, Stream?> OpenAsset { get; init; }
    public int MaxVertices { get; init; } = 1_000_000;
    public int MaxTriangles { get; init; } = 2_000_000;
    public int MaxFaceVertices { get; init; } = 256;   // one face may not have more corners than this
}

public sealed class ObjLoader
{
    public Mesh Load(TextReader input, ObjLoadOptions options);
}
```

`ObjLoader` reads `v`/`vt`/`vn`/`s`/`mtllib`/`usemtl`/`f` directives into a single exploded (non-deduplicated) indexed `Mesh`. Two details are worth knowing:

**Ear-clipping triangulation.** A polygonal face (more than three vertices) is triangulated by ear clipping against the face's own Newell-normal projection plane, not a naive fan - so concave faces triangulate correctly, and a genuinely self-intersecting or degenerate face fails with `InvalidDataException` rather than producing garbage geometry:

```csharp
private static List<(int A, int B, int C)> Triangulate(Vector3[] facePositions)
{
    // ... computes the face normal via Newell's method, projects to 2D,
    // then repeatedly clips a convex, unobstructed "ear" vertex until three remain.
}
```

When the file supplies no `vn` at all, per-vertex normals are synthesized instead: each triangle's face normal accumulates into every vertex it touches, scoped by the `s` smoothing-group boundary active when that face was declared - a smoothing-group change (or an explicit `s 0`) produces a hard edge rather than smoothing across it.

**Asset-root sandboxing.** Every companion file (an `mtllib` reference, or an MTL's `map_Kd` texture) is resolved through `ValidatedFullPath` before `ObjLoadOptions.OpenAsset` is ever called:

```csharp
private static string ValidatedFullPath(ObjLoadOptions options, string relativePath)
{
    var root = Path.GetFullPath(options.AssetRoot);
    var rootWithSep = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
    var full = Path.GetFullPath(Path.Combine(root, relativePath));
    if (!string.Equals(full, root, StringComparison.Ordinal) && !full.StartsWith(rootWithSep, StringComparison.Ordinal))
        throw new AssetPathRejectedException(relativePath, "Resolved asset path escapes the configured asset root.");
    return full;
}
```

A path that canonicalizes outside `AssetRoot` - a `../` traversal, an absolute path pointing elsewhere, a symlink escape - throws `AssetPathRejectedException` (`Path`, `Reason`) before your `OpenAsset` callback ever sees it. An untrusted or attacker-supplied OBJ/MTL pair cannot read files outside the directory you designate as its asset root.

Vertex/triangle counts are checked against `MaxVertices`/`MaxTriangles` as parsing proceeds, failing with `InvalidDataException` before an oversized allocation rather than after.

## Presenting a scene

```csharp
public sealed class SceneView : Control
{
    public Scene? Scene { get; init; }
    public Camera Camera { get; init; }
    public ImageProtocol Protocol { get; init; }
}
```

`SceneView.RenderCore` allocates a `PixelSurface` sized to its `Bounds` times the negotiated (or default 8×16) cell-pixel geometry, clears it, calls `SoftwareRenderer3D.Render` into it, negotiates a presenter via `ImageProtocolNegotiator.Negotiate`, and submits the result as a `PixelLease` through `Frame.SubmitLayer` - exactly the same terminal-presentation path a decoded image uses (see [Images](images.md)), so a `SceneView` needs the same presenters registered before anything appears.
