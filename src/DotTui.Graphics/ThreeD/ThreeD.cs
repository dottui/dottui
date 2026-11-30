// SPDX-License-Identifier: MIT

using System.Globalization;
using System.Numerics;
namespace DotTui.Graphics.ThreeD;

using DotTui;
using DotTui.Graphics;
using DotTui.Internal;

/// <summary>A single mesh vertex with a world-local position, shading normal, texture coordinate and per-vertex tint.</summary>
/// <param name="Position">The vertex position in the mesh's local (model) space.</param>
/// <param name="Normal">The unit-length (or near-unit) shading normal used for lighting.</param>
/// <param name="TextureCoordinate">The UV texture coordinate, in the [0,1] range for an unwrapped mesh.</param>
/// <param name="Color">A per-vertex colour multiplier blended with the <see cref="Material"/> colour.</param>
[System.Diagnostics.CodeAnalysis.Experimental("DOTTUI002")]
public readonly record struct Vertex(Vector3 Position, Vector3 Normal, Vector2 TextureCoordinate, Vector4 Color);

/// <summary>An immutable indexed triangle mesh: a flat vertex list plus a triangle-index list (three indices per triangle).</summary>
[System.Diagnostics.CodeAnalysis.Experimental("DOTTUI002")]
public sealed class Mesh
{
    /// <summary>The mesh's vertices, referenced by <see cref="Indices"/>.</summary>
    public IReadOnlyList<Vertex> Vertices { get; }
    /// <summary>The triangle indices into <see cref="Vertices"/>, three per triangle.</summary>
    public IReadOnlyList<int> Indices { get; }
    /// <summary>Creates a mesh, validating that every index is in range and the index count is a multiple of three.</summary>
    /// <exception cref="ArgumentException"><paramref name="indices"/> contains an out-of-range index, or its count is not a multiple of three.</exception>
    public Mesh(IReadOnlyList<Vertex> vertices, IReadOnlyList<int> indices) { Vertices = vertices; Indices = indices; if (indices.Any(i => i < 0 || i >= vertices.Count) || indices.Count % 3 != 0) throw new ArgumentException("Invalid indexed mesh."); }
}

/// <summary>Selects how a <see cref="Texture"/> is sampled between texel centres.</summary>
[System.Diagnostics.CodeAnalysis.Experimental("DOTTUI002")]
public enum TextureFilter
{
    /// <summary>Samples the nearest texel; blocky, no interpolation.</summary>
    Nearest,
    /// <summary>Bilinearly interpolates between the four nearest texels.</summary>
    Bilinear
}

/// <summary>Selects how a <see cref="Texture"/> is sampled outside the [0,1] UV range.</summary>
[System.Diagnostics.CodeAnalysis.Experimental("DOTTUI002")]
public enum TextureWrap
{
    /// <summary>Clamps out-of-range coordinates to the texture edge.</summary>
    Clamp,
    /// <summary>Wraps out-of-range coordinates around, tiling the texture.</summary>
    Repeat
}

/// <summary>Surface appearance applied to a <see cref="SceneNode"/>'s mesh: base colour, optional transparency/alpha-test, optional texture and lighting mode.</summary>
[System.Diagnostics.CodeAnalysis.Experimental("DOTTUI002")]
public sealed class Material
{
    /// <summary>The base colour multiplier, blended with each vertex's <see cref="Vertex.Color"/> and any <see cref="Texture"/> sample.</summary>
    public Vector4 Color { get; init; } = Vector4.One;
    /// <summary>When true, triangles using this material are rasterized back-to-front after all opaque triangles, blended by alpha instead of depth-tested and written.</summary>
    public bool Transparent { get; init; }
    /// <summary>When greater than zero, a sampled/blended alpha below this threshold discards the pixel instead of shading it.</summary>
    public float AlphaTest { get; init; }
    /// <summary>The optional texture sampled per-pixel; when null, only <see cref="Color"/> and vertex colour are used.</summary>
    public Texture? Texture { get; init; }
    /// <summary>How <see cref="Texture"/> is sampled between texel centres.</summary>
    public TextureFilter TextureFilter { get; init; } = TextureFilter.Bilinear;
    /// <summary>How <see cref="Texture"/> is sampled outside the [0,1] UV range.</summary>
    public TextureWrap TextureWrap { get; init; } = TextureWrap.Repeat;
    /// <summary>When true, the material is shaded at full brightness regardless of scene lights (no Lambert term applied).</summary>
    public bool Unlit { get; init; }
}

/// <summary>A sampled image bound to a <see cref="Material"/>.</summary>
[System.Diagnostics.CodeAnalysis.Experimental("DOTTUI002")]
public sealed class Texture
{
    /// <summary>The backing pixel data sampled by <see cref="SoftwareRenderer3D"/>.</summary>
    public PixelSurface Surface { get; }
    /// <summary>Wraps an existing pixel surface as a texture.</summary>
    public Texture(PixelSurface surface) => Surface = surface;
}

/// <summary>A node in a <see cref="Scene"/>'s transform hierarchy: an optional mesh/material to draw, a local transform, and child nodes. Cycles and a hierarchy depth beyond 256 are rejected.</summary>
[System.Diagnostics.CodeAnalysis.Experimental("DOTTUI002")]
public sealed class SceneNode
{
    internal const int MaxDepth = 256;
    private readonly List<SceneNode> _children = [];
    /// <summary>An optional display name for the node.</summary>
    public string? Name { get; init; }
    /// <summary>The mesh drawn at this node, or null to draw nothing (a pure transform/grouping node).</summary>
    public Mesh? Mesh { get; set; }
    /// <summary>The material applied when rendering <see cref="Mesh"/>.</summary>
    public Material Material { get; set; } = new();
    /// <summary>The node's transform relative to its <see cref="Parent"/> (or to world space, for a root node).</summary>
    public Matrix4x4 LocalTransform { get; set; } = Matrix4x4.Identity;
    /// <summary>When false, this node and its subtree are skipped during rendering.</summary>
    public bool Visible { get; set; } = true;
    /// <summary>The parent node, or null for a node not yet added to another node or a <see cref="Scene"/>.</summary>
    public SceneNode? Parent { get; private set; }
    /// <summary>The node's direct children, in the order they were added.</summary>
    public IReadOnlyList<SceneNode> Children => _children;
    internal int Depth { get; private set; }

    /// <summary>Adds <paramref name="child"/> as a child of this node.</summary>
    /// <exception cref="InvalidOperationException"><paramref name="child"/> is an ancestor of this node (would create a cycle), already has a parent, or the resulting subtree would exceed the maximum hierarchy depth of 256.</exception>
    public void Add(SceneNode child)
    {
        ArgumentNullException.ThrowIfNull(child);
        for (var p = this; p is not null; p = p.Parent) if (ReferenceEquals(p, child)) throw new InvalidOperationException("Scene transform cycle.");
        if (child.Parent is not null) throw new InvalidOperationException("Scene node already has a parent.");
        var height = child.ComputeSubtreeHeight();
        if (Depth + 1 + height > MaxDepth) throw new SceneDepthExceededException();
        child.Parent = this;
        _children.Add(child);
        child.SetDepthRecursive(Depth + 1);
    }

    internal int ComputeSubtreeHeight()
    {
        var max = 0;
        foreach (var c in _children) max = Math.Max(max, 1 + c.ComputeSubtreeHeight());
        return max;
    }

    internal void SetDepthRecursive(int depth)
    {
        Depth = depth;
        foreach (var c in _children) c.SetDepthRecursive(depth + 1);
    }
}

/// <summary>A collection of root <see cref="SceneNode"/> hierarchies plus the lights and ambient level used to render them.</summary>
[System.Diagnostics.CodeAnalysis.Experimental("DOTTUI002")]
public sealed class Scene
{
    private readonly List<SceneNode> _nodes = [];
    /// <summary>The root nodes added to the scene, in the order they were added.</summary>
    public IReadOnlyList<SceneNode> Nodes => _nodes;
    /// <summary>The directional (sun-like) lights contributing to Lambert shading.</summary>
    public List<DirectionalLight> DirectionalLights { get; } = [];
    /// <summary>The point lights contributing to Lambert shading, attenuated by distance.</summary>
    public List<PointLight> PointLights { get; } = [];
    /// <summary>The constant ambient light term added regardless of light direction.</summary>
    public float AmbientIntensity { get; set; } = 0.1f;

    /// <summary>Adds <paramref name="node"/> as a root node of the scene.</summary>
    /// <exception cref="InvalidOperationException"><paramref name="node"/> already has a parent, or its subtree would exceed the maximum hierarchy depth of 256.</exception>
    public void Add(SceneNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (node.Parent is not null) throw new InvalidOperationException();
        var height = node.ComputeSubtreeHeight();
        if (1 + height > SceneNode.MaxDepth) throw new SceneDepthExceededException();
        node.SetDepthRecursive(1);
        _nodes.Add(node);
    }
}

/// <summary>Thrown when adding a <see cref="SceneNode"/> would make a scene's node hierarchy exceed the maximum depth of 256.</summary>
[System.Diagnostics.CodeAnalysis.Experimental("DOTTUI002")]
public sealed class SceneDepthExceededException : InvalidOperationException
{
    /// <summary>Creates the exception with a fixed descriptive message.</summary>
    public SceneDepthExceededException() : base("Scene node hierarchy exceeded the maximum depth of 256.") { }
}

/// <summary>A view and projection transform pair used by <see cref="SoftwareRenderer3D"/>; either a perspective or orthographic projection may be assigned to <see cref="Projection"/> (e.g. via <see cref="Matrix4x4.CreatePerspectiveFieldOfView"/> or <see cref="Matrix4x4.CreateOrthographic"/>).</summary>
[System.Diagnostics.CodeAnalysis.Experimental("DOTTUI002")]
public sealed class Camera
{
    /// <summary>The world-to-view transform.</summary>
    public Matrix4x4 View { get; set; } = Matrix4x4.Identity;
    /// <summary>The view-to-clip-space projection transform.</summary>
    public Matrix4x4 Projection { get; set; } = Matrix4x4.Identity;
    /// <summary>The near clip distance.</summary>
    public float Near { get; init; } = 0.1f;
    /// <summary>The far clip distance.</summary>
    public float Far { get; init; } = 1000;
    /// <summary>Creates a camera with the default near/far distances and identity view/projection.</summary>
    public Camera() { }
    /// <summary>Creates a camera with the given near/far clip distances.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="near"/> is not finite or not positive, or <paramref name="far"/> is not finite or not greater than <paramref name="near"/>.</exception>
    public Camera(float near, float far) { if (!float.IsFinite(near) || near <= 0 || !float.IsFinite(far) || far <= near) throw new ArgumentOutOfRangeException(); Near = near; Far = far; }
}
/// <summary>A directional (parallel-ray, sun-like) light contributing Lambert shading uniformly across the scene.</summary>
/// <param name="Direction">The direction the light travels (not the direction to the light).</param>
/// <param name="Color">The light colour.</param>
/// <param name="Intensity">The light intensity multiplier.</param>
[System.Diagnostics.CodeAnalysis.Experimental("DOTTUI002")]
public sealed record DirectionalLight(Vector3 Direction, Vector3 Color, float Intensity = 1);
/// <summary>A point light contributing Lambert shading, attenuated by distance from <see cref="Position"/>.</summary>
/// <param name="Position">The light's world-space position.</param>
/// <param name="Color">The light colour.</param>
/// <param name="Intensity">The light intensity multiplier.</param>
[System.Diagnostics.CodeAnalysis.Experimental("DOTTUI002")]
public sealed record PointLight(Vector3 Position, Vector3 Color, float Intensity = 1);

/// <summary>
/// Software rasterizer over a <see cref="PixelSurface"/>. Pipeline per triangle: homogeneous six-plane
/// Sutherland-Hodgman clipping (before perspective division, so a w&lt;=0 vertex never reaches a divide),
/// perspective divide, counter-clockwise-front-face backface culling (evaluated in NDC, before the
/// screen-Y inversion applied when mapping to pixel space), top-left-rule scanline rasterization with a
/// reused float depth buffer (+infinity reset, strict less-than test), perspective-correct interpolation
/// of world position/normal/UV/vertex-color, Lambert (ambient + directional + point) or unlit shading,
/// optional nearest/bilinear texture sampling with alpha-test, and a final back-to-front
/// camera-space-centroid sort for triangles whose material is <see cref="Material.Transparent"/> (a
/// per-triangle painter's-algorithm approximation, not full order-independent transparency).
/// Clip space convention: -w &lt;= x,y &lt;= w and 0 &lt;= z &lt;= w (matching System.Numerics'
/// CreatePerspectiveFieldOfView/CreateOrthographic depth range), row-vector transform convention
/// (local * parent world, world * view * projection). Entirely software: no GPU/game-engine
/// integration, glTF import, or skeletal animation/physics is implemented.
/// </summary>
[System.Diagnostics.CodeAnalysis.Experimental("DOTTUI002")]
public sealed class SoftwareRenderer3D
{
    private static readonly ClipPlane[] Planes = [ClipPlane.NegX, ClipPlane.PosX, ClipPlane.NegY, ClipPlane.PosY, ClipPlane.Near, ClipPlane.Far];

    private float[] _depth = [];
    private readonly ClipVertex[] _clipBufferA = new ClipVertex[9];
    private readonly ClipVertex[] _clipBufferB = new ClipVertex[9];

    /// <summary>Renders <paramref name="scene"/> as seen through <paramref name="camera"/> into <paramref name="target"/>, resizing the internal depth buffer as needed. Opaque triangles are depth-tested and written first; transparent triangles are then sorted back-to-front by camera-space depth and alpha-blended without writing depth.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="scene"/>, <paramref name="camera"/>, or <paramref name="target"/> is null.</exception>
    public void Render(Scene scene, Camera camera, PixelSurface target, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(camera);
        ArgumentNullException.ThrowIfNull(target);
        if (target.Width == 0 || target.Height == 0) return;
        var pixelCount = target.Width * target.Height;
        if (_depth.Length < pixelCount) _depth = new float[pixelCount];
        Array.Fill(_depth, float.PositiveInfinity, 0, pixelCount);
        var opaque = new List<PreparedTriangle>();
        var transparent = new List<PreparedTriangle>();
        CollectTriangles(scene, camera, target, opaque, transparent, cancellationToken);
        foreach (var tri in opaque) RasterizeTriangle(tri, target, _depth, scene, writeDepth: true, blend: false);
        transparent.Sort(static (x, y) => y.CameraDepth.CompareTo(x.CameraDepth));
        foreach (var tri in transparent) RasterizeTriangle(tri, target, _depth, scene, writeDepth: false, blend: true);
    }

    private void CollectTriangles(Scene scene, Camera camera, PixelSurface surface, List<PreparedTriangle> opaque, List<PreparedTriangle> transparent, CancellationToken token)
    {
        var viewProjection = camera.View * camera.Projection;
        var triangleCounter = 0;
        foreach (var node in scene.Nodes) Walk(node, Matrix4x4.Identity);
        return;

        void Walk(SceneNode node, Matrix4x4 parentWorld)
        {
            if (!node.Visible) return;
            var world = node.LocalTransform * parentWorld;
            if (node.Mesh is not null)
            {
                if (!Matrix4x4.Invert(world, out var invWorld)) invWorld = world;
                var normalMatrix = Matrix4x4.Transpose(invWorld);
                var mesh = node.Mesh;
                var bucket = node.Material.Transparent ? transparent : opaque;
                for (var i = 0; i < mesh.Indices.Count; i += 3)
                {
                    if (++triangleCounter % 256 == 0) token.ThrowIfCancellationRequested();
                    var v0 = mesh.Vertices[mesh.Indices[i]];
                    var v1 = mesh.Vertices[mesh.Indices[i + 1]];
                    var v2 = mesh.Vertices[mesh.Indices[i + 2]];
                    _clipBufferA[0] = MakeClipVertex(v0, world, normalMatrix, viewProjection);
                    _clipBufferA[1] = MakeClipVertex(v1, world, normalMatrix, viewProjection);
                    _clipBufferA[2] = MakeClipVertex(v2, world, normalMatrix, viewProjection);
                    var count = 3;
                    var src = _clipBufferA;
                    var dst = _clipBufferB;
                    foreach (var plane in Planes)
                    {
                        count = ClipAgainstPlane(plane, src, count, dst);
                        (src, dst) = (dst, src);
                        if (count == 0) break;
                    }
                    if (count < 3) continue;
                    for (var f = 1; f < count - 1; f++)
                    {
                        if (TryBuildTriangle(src[0], src[f], src[f + 1], surface, out var prepared))
                        {
                            prepared.Material = node.Material;
                            bucket.Add(prepared);
                        }
                    }
                }
            }
            foreach (var child in node.Children) Walk(child, world);
        }
    }

    private static ClipVertex MakeClipVertex(Vertex v, Matrix4x4 world, Matrix4x4 normalMatrix, Matrix4x4 viewProjection)
    {
        var worldPos = Vector3.Transform(v.Position, world);
        var n = Vector3.TransformNormal(v.Normal, normalMatrix);
        var worldNormal = n.LengthSquared() > 1e-12f ? Vector3.Normalize(n) : v.Normal;
        var clip = Vector4.Transform(new Vector4(worldPos, 1f), viewProjection);
        return new ClipVertex { Clip = clip, WorldPosition = worldPos, Normal = worldNormal, UV = v.TextureCoordinate, Color = v.Color };
    }

    private enum ClipPlane { NegX, PosX, NegY, PosY, Near, Far }

    private static float PlaneDistance(ClipPlane plane, Vector4 c) => plane switch
    {
        ClipPlane.NegX => c.W + c.X,
        ClipPlane.PosX => c.W - c.X,
        ClipPlane.NegY => c.W + c.Y,
        ClipPlane.PosY => c.W - c.Y,
        ClipPlane.Near => c.Z,
        ClipPlane.Far => c.W - c.Z,
        _ => 0f,
    };

    private static int ClipAgainstPlane(ClipPlane plane, ClipVertex[] input, int count, ClipVertex[] output)
    {
        if (count == 0) return 0;
        var outCount = 0;
        for (var i = 0; i < count; i++)
        {
            var cur = input[i];
            var next = input[(i + 1) % count];
            var dCur = PlaneDistance(plane, cur.Clip);
            var dNext = PlaneDistance(plane, next.Clip);
            var curInside = dCur >= 0f;
            if (curInside) output[outCount++] = cur;
            if (curInside != dNext >= 0f)
            {
                var t = dCur / (dCur - dNext);
                output[outCount++] = LerpClipVertex(cur, next, t);
            }
        }
        return outCount;
    }

    private static ClipVertex LerpClipVertex(ClipVertex a, ClipVertex b, float t) => new()
    {
        Clip = Vector4.Lerp(a.Clip, b.Clip, t),
        WorldPosition = Vector3.Lerp(a.WorldPosition, b.WorldPosition, t),
        Normal = Vector3.Lerp(a.Normal, b.Normal, t),
        UV = Vector2.Lerp(a.UV, b.UV, t),
        Color = Vector4.Lerp(a.Color, b.Color, t),
    };

    private static bool TryBuildTriangle(ClipVertex a, ClipVertex b, ClipVertex c, PixelSurface surface, out PreparedTriangle triangle)
    {
        triangle = default;
        if (a.Clip.W <= 1e-6f || b.Clip.W <= 1e-6f || c.Clip.W <= 1e-6f) return false;
        var ndcA = new Vector3(a.Clip.X, a.Clip.Y, a.Clip.Z) / a.Clip.W;
        var ndcB = new Vector3(b.Clip.X, b.Clip.Y, b.Clip.Z) / b.Clip.W;
        var ndcC = new Vector3(c.Clip.X, c.Clip.Y, c.Clip.Z) / c.Clip.W;
        // Backface cull: counter-clockwise front faces, evaluated in NDC (y-up) before screen-Y inversion.
        var signedArea = (ndcB.X - ndcA.X) * (ndcC.Y - ndcA.Y) - (ndcB.Y - ndcA.Y) * (ndcC.X - ndcA.X);
        if (signedArea <= 0f) return false;
        triangle.V0 = ToRasterVertex(a, ndcA, surface);
        triangle.V1 = ToRasterVertex(b, ndcB, surface);
        triangle.V2 = ToRasterVertex(c, ndcC, surface);
        triangle.CameraDepth = (a.Clip.W + b.Clip.W + c.Clip.W) / 3f;
        return true;
    }

    private static RasterVertex ToRasterVertex(ClipVertex v, Vector3 ndc, PixelSurface surface)
    {
        var invW = 1f / v.Clip.W;
        return new RasterVertex
        {
            Screen = new Vector2((ndc.X + 1f) * 0.5f * (surface.Width - 1), (1f - ndc.Y) * 0.5f * (surface.Height - 1)),
            NdcZ = ndc.Z,
            InvW = invW,
            WorldPosOverW = v.WorldPosition * invW,
            NormalOverW = v.Normal * invW,
            UVOverW = v.UV * invW,
            ColorOverW = v.Color * invW,
        };
    }

    private static float Edge(Vector2 a, Vector2 b, Vector2 p) => (b.X - a.X) * (p.Y - a.Y) - (b.Y - a.Y) * (p.X - a.X);
    private static bool IsTopLeftEdge(Vector2 a, Vector2 b) => (a.Y == b.Y && b.X < a.X) || b.Y < a.Y;

    private static void RasterizeTriangle(PreparedTriangle tri, PixelSurface surface, float[] depth, Scene scene, bool writeDepth, bool blend)
    {
        var p0 = tri.V0;
        var p1 = tri.V1;
        var p2 = tri.V2;
        var area = Edge(p0.Screen, p1.Screen, p2.Screen);
        if (area == 0f) return;
        if (area < 0f) { (p1, p2) = (p2, p1); area = -area; }
        var minX = Math.Max(0, (int)MathF.Floor(MathF.Min(p0.Screen.X, MathF.Min(p1.Screen.X, p2.Screen.X))));
        var maxX = Math.Min(surface.Width - 1, (int)MathF.Ceiling(MathF.Max(p0.Screen.X, MathF.Max(p1.Screen.X, p2.Screen.X))));
        var minY = Math.Max(0, (int)MathF.Floor(MathF.Min(p0.Screen.Y, MathF.Min(p1.Screen.Y, p2.Screen.Y))));
        var maxY = Math.Min(surface.Height - 1, (int)MathF.Ceiling(MathF.Max(p0.Screen.Y, MathF.Max(p1.Screen.Y, p2.Screen.Y))));
        if (minX > maxX || minY > maxY) return;
        var bias0 = IsTopLeftEdge(p1.Screen, p2.Screen) ? 0f : -1e-4f;
        var bias1 = IsTopLeftEdge(p2.Screen, p0.Screen) ? 0f : -1e-4f;
        var bias2 = IsTopLeftEdge(p0.Screen, p1.Screen) ? 0f : -1e-4f;
        for (var y = minY; y <= maxY; y++)
        {
            for (var x = minX; x <= maxX; x++)
            {
                var p = new Vector2(x + 0.5f, y + 0.5f);
                var w0 = Edge(p1.Screen, p2.Screen, p) + bias0;
                var w1 = Edge(p2.Screen, p0.Screen, p) + bias1;
                var w2 = Edge(p0.Screen, p1.Screen, p) + bias2;
                if (w0 < 0f || w1 < 0f || w2 < 0f) continue;
                var l0 = w0 / area;
                var l1 = w1 / area;
                var l2 = w2 / area;
                var ndcZ = l0 * p0.NdcZ + l1 * p1.NdcZ + l2 * p2.NdcZ;
                if (ndcZ < 0f || ndcZ > 1f) continue;
                var idx = y * surface.Width + x;
                if (ndcZ >= depth[idx]) continue;
                var invW = l0 * p0.InvW + l1 * p1.InvW + l2 * p2.InvW;
                if (invW <= 0f) continue;
                var worldPos = (l0 * p0.WorldPosOverW + l1 * p1.WorldPosOverW + l2 * p2.WorldPosOverW) / invW;
                var normal = (l0 * p0.NormalOverW + l1 * p1.NormalOverW + l2 * p2.NormalOverW) / invW;
                var uv = (l0 * p0.UVOverW + l1 * p1.UVOverW + l2 * p2.UVOverW) / invW;
                var vertexColor = (l0 * p0.ColorOverW + l1 * p1.ColorOverW + l2 * p2.ColorOverW) / invW;
                var shaded = Shade(worldPos, normal, uv, vertexColor, tri.Material, scene);
                if (!tri.Material.Transparent && tri.Material.AlphaTest > 0f && shaded.W < tri.Material.AlphaTest) continue;
                WritePixel(surface, x, y, shaded, blend);
                if (writeDepth) depth[idx] = ndcZ;
            }
        }
    }

    private static Vector4 Shade(Vector3 worldPos, Vector3 normal, Vector2 uv, Vector4 vertexColor, Material material, Scene scene)
    {
        var n = normal.LengthSquared() > 1e-12f ? Vector3.Normalize(normal) : Vector3.UnitY;
        var albedo = new Vector3(material.Color.X, material.Color.Y, material.Color.Z) * new Vector3(vertexColor.X, vertexColor.Y, vertexColor.Z);
        var alpha = material.Color.W * vertexColor.W;
        if (material.Texture is not null)
        {
            var tex = SampleTexture(material.Texture, uv, material.TextureFilter, material.TextureWrap);
            albedo *= new Vector3(tex.X, tex.Y, tex.Z);
            alpha *= tex.W;
        }
        Vector3 lit;
        if (material.Unlit)
        {
            lit = albedo;
        }
        else
        {
            var accumulated = albedo * scene.AmbientIntensity;
            foreach (var light in scene.DirectionalLights)
            {
                var l = -Vector3.Normalize(light.Direction);
                var ndotl = MathF.Max(0f, Vector3.Dot(n, l));
                accumulated += albedo * light.Color * (light.Intensity * ndotl);
            }
            foreach (var light in scene.PointLights)
            {
                var toLight = light.Position - worldPos;
                var distSq = MathF.Max(toLight.LengthSquared(), 1e-6f);
                var l = toLight / MathF.Sqrt(distSq);
                var ndotl = MathF.Max(0f, Vector3.Dot(n, l));
                var attenuation = 1f / (1f + distSq);
                accumulated += albedo * light.Color * (light.Intensity * ndotl * attenuation);
            }
            lit = accumulated;
        }
        return new Vector4(Math.Clamp(lit.X, 0f, 1f), Math.Clamp(lit.Y, 0f, 1f), Math.Clamp(lit.Z, 0f, 1f), Math.Clamp(alpha, 0f, 1f));
    }

    private static Vector4 SampleTexture(Texture texture, Vector2 uv, TextureFilter filter, TextureWrap wrap)
    {
        var surface = texture.Surface;
        if (surface.Width == 0 || surface.Height == 0) return Vector4.One;
        if (filter == TextureFilter.Nearest)
        {
            var x = WrapIndex((int)MathF.Floor(uv.X * surface.Width), surface.Width, wrap);
            var y = WrapIndex((int)MathF.Floor(uv.Y * surface.Height), surface.Height, wrap);
            return ReadTexel(surface, x, y);
        }
        var fx = uv.X * surface.Width - 0.5f;
        var fy = uv.Y * surface.Height - 0.5f;
        var x0 = (int)MathF.Floor(fx);
        var y0 = (int)MathF.Floor(fy);
        var tx = fx - x0;
        var ty = fy - y0;
        var c00 = ReadTexel(surface, WrapIndex(x0, surface.Width, wrap), WrapIndex(y0, surface.Height, wrap));
        var c10 = ReadTexel(surface, WrapIndex(x0 + 1, surface.Width, wrap), WrapIndex(y0, surface.Height, wrap));
        var c01 = ReadTexel(surface, WrapIndex(x0, surface.Width, wrap), WrapIndex(y0 + 1, surface.Height, wrap));
        var c11 = ReadTexel(surface, WrapIndex(x0 + 1, surface.Width, wrap), WrapIndex(y0 + 1, surface.Height, wrap));
        return Vector4.Lerp(Vector4.Lerp(c00, c10, tx), Vector4.Lerp(c01, c11, tx), ty);
    }

    private static int WrapIndex(int v, int size, TextureWrap wrap)
    {
        if (size <= 1) return 0;
        if (wrap == TextureWrap.Repeat) { var m = v % size; return m < 0 ? m + size : m; }
        return Math.Clamp(v, 0, size - 1);
    }

    private static Vector4 ReadTexel(PixelSurface surface, int x, int y)
    {
        var row = surface.Pixels.Span.Slice(y * surface.Stride + x * 4, 4);
        return new Vector4(row[0] / 255f, row[1] / 255f, row[2] / 255f, row[3] / 255f);
    }

    private static void WritePixel(PixelSurface surface, int x, int y, Vector4 color, bool blend)
    {
        var row = surface.GetRow(y).Slice(x * 4, 4);
        if (!blend)
        {
            row[0] = (byte)Math.Clamp(color.X * 255f, 0, 255);
            row[1] = (byte)Math.Clamp(color.Y * 255f, 0, 255);
            row[2] = (byte)Math.Clamp(color.Z * 255f, 0, 255);
            row[3] = (byte)Math.Clamp(color.W * 255f, 0, 255);
            return;
        }
        var dstR = row[0] / 255f;
        var dstG = row[1] / 255f;
        var dstB = row[2] / 255f;
        var dstA = row[3] / 255f;
        var srcA = color.W;
        var outA = srcA + dstA * (1f - srcA);
        float outR = 0, outG = 0, outB = 0;
        if (outA > 1e-6f)
        {
            outR = (color.X * srcA + dstR * dstA * (1f - srcA)) / outA;
            outG = (color.Y * srcA + dstG * dstA * (1f - srcA)) / outA;
            outB = (color.Z * srcA + dstB * dstA * (1f - srcA)) / outA;
        }
        row[0] = (byte)Math.Clamp(outR * 255f, 0, 255);
        row[1] = (byte)Math.Clamp(outG * 255f, 0, 255);
        row[2] = (byte)Math.Clamp(outB * 255f, 0, 255);
        row[3] = (byte)Math.Clamp(outA * 255f, 0, 255);
    }

    private struct ClipVertex
    {
        public Vector4 Clip;
        public Vector3 WorldPosition;
        public Vector3 Normal;
        public Vector2 UV;
        public Vector4 Color;
    }

    private struct RasterVertex
    {
        public Vector2 Screen;
        public float NdcZ;
        public float InvW;
        public Vector3 WorldPosOverW;
        public Vector3 NormalOverW;
        public Vector2 UVOverW;
        public Vector4 ColorOverW;
    }

    private struct PreparedTriangle
    {
        public RasterVertex V0, V1, V2;
        public Material Material;
        public float CameraDepth;
    }
}

/// <summary>Options controlling <see cref="ObjLoader.Load"/>: where companion asset files may be resolved from and hard ceilings on the resulting mesh size.</summary>
[System.Diagnostics.CodeAnalysis.Experimental("DOTTUI002")]
public sealed record ObjLoadOptions
{
    /// <summary>The canonical directory companion files (`mtllib`, `map_Kd`) must resolve within; a resolved path escaping this root is rejected with <see cref="AssetPathRejectedException"/>.</summary>
    public required string AssetRoot { get; init; }
    /// <summary>Opens a companion file by its path relative to <see cref="AssetRoot"/>, or returns null if it cannot be found.</summary>
    public required Func<string, Stream?> OpenAsset { get; init; }
    /// <summary>The maximum number of vertices the loaded mesh may contain.</summary>
    public int MaxVertices { get; init; } = 1_000_000;
    /// <summary>The maximum number of triangles the loaded mesh may contain.</summary>
    public int MaxTriangles { get; init; } = 2_000_000;
    /// <summary>The maximum number of corners one face may have. Triangulating a face costs the square of its corner count at best and the cube at worst, so this bounds the work one line of a file can ask for.</summary>
    public int MaxFaceVertices { get; init; } = 256;
}

/// <summary>
/// Loads a Wavefront OBJ (plus an optional referenced MTL subset: newmtl/Kd/Ka/d/Tr/map_Kd) into a
/// single exploded (non-deduplicated) indexed <see cref="Mesh"/>. Polygonal faces are triangulated via
/// ear clipping (rejecting degenerate/self-intersecting faces), not a naive fan, so concave faces
/// triangulate correctly. When the file omits `vn` entirely, per-vertex normals are synthesized from
/// face normals accumulated within each `s` smoothing-group boundary (a different smoothing group, or a
/// group change, produces a hard edge). Every companion file (`mtllib`, `map_Kd`) is opened only through
/// <see cref="ObjLoadOptions.OpenAsset"/> after its path is canonicalized against
/// <see cref="ObjLoadOptions.AssetRoot"/> and rejected with <see cref="AssetPathRejectedException"/> if
/// the resolved path escapes the root.
/// </summary>
[System.Diagnostics.CodeAnalysis.Experimental("DOTTUI002")]
public sealed class ObjLoader
{
    /// <summary>Parses <paramref name="input"/> as a Wavefront OBJ into a single indexed mesh, resolving any referenced MTL/texture files through <paramref name="options"/>.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="input"/> or <paramref name="options"/> is null.</exception>
    /// <exception cref="AssetPathRejectedException">A referenced companion file's resolved path escapes <see cref="ObjLoadOptions.AssetRoot"/>.</exception>
    public Mesh Load(TextReader input, ObjLoadOptions options)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(options);
        var positions = new List<Vector3>();
        var normals = new List<Vector3>();
        var uvs = new List<Vector2>();
        var materials = new Dictionary<string, ObjMaterialData>(StringComparer.Ordinal);
        var faces = new List<ObjFace>();
        var smoothingGroup = 0;
        var currentColor = Vector4.One;
        string? line;
        while ((line = input.ReadLine()) is not null)
        {
            var t = line.Trim();
            if (t.Length == 0 || t.StartsWith('#')) continue;
            var p = t.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            switch (p[0])
            {
                case "v":
                    positions.Add(new Vector3(float.Parse(p[1], CultureInfo.InvariantCulture), float.Parse(p[2], CultureInfo.InvariantCulture), float.Parse(p[3], CultureInfo.InvariantCulture)));
                    break;
                case "vn":
                    normals.Add(Vector3.Normalize(new Vector3(float.Parse(p[1], CultureInfo.InvariantCulture), float.Parse(p[2], CultureInfo.InvariantCulture), float.Parse(p[3], CultureInfo.InvariantCulture))));
                    break;
                case "vt":
                    uvs.Add(new Vector2(float.Parse(p[1], CultureInfo.InvariantCulture), p.Length > 2 ? float.Parse(p[2], CultureInfo.InvariantCulture) : 0f));
                    break;
                case "s":
                    smoothingGroup = p.Length > 1 && int.TryParse(p[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var sg) ? sg : 0;
                    break;
                case "mtllib":
                    if (p.Length > 1) LoadMtlLib(p[1], options, materials);
                    break;
                case "usemtl":
                    currentColor = p.Length > 1 && materials.TryGetValue(p[1], out var mat) ? mat.DiffuseColor : Vector4.One;
                    break;
                case "f":
                    if (p.Length < 4) throw new InvalidDataException("Degenerate OBJ face.");
                    var refs = new ObjVertexRef[p.Length - 1];
                    for (var i = 1; i < p.Length; i++) refs[i - 1] = ParseRef(p[i], positions.Count, uvs.Count, normals.Count);
                    faces.Add(new ObjFace(refs, smoothingGroup, currentColor));
                    break;
            }
            if (positions.Count > options.MaxVertices) throw new InvalidDataException("OBJ vertex limit exceeded.");
        }
        return BuildMesh(faces, positions, normals, uvs, options);
    }

    private static Mesh BuildMesh(List<ObjFace> faces, List<Vector3> positions, List<Vector3> normals, List<Vector2> uvs, ObjLoadOptions options)
    {
        var useSmoothing = normals.Count == 0;
        var smoothAccum = useSmoothing ? new Dictionary<(int Position, int Group), Vector3>() : null;
        var faceTriangles = new List<(ObjFace Face, int A, int B, int C)>();
        var triangleCount = 0;
        foreach (var face in faces)
        {
            if (face.Refs.Length > options.MaxFaceVertices) throw new InvalidDataException($"OBJ face vertex limit exceeded: a face has {face.Refs.Length} corners and MaxFaceVertices is {options.MaxFaceVertices}.");
            var facePositions = new Vector3[face.Refs.Length];
            for (var i = 0; i < face.Refs.Length; i++) facePositions[i] = positions[face.Refs[i].Position];
            var tris = Triangulate(facePositions);
            triangleCount += tris.Count;
            if (triangleCount > options.MaxTriangles) throw new InvalidDataException("OBJ triangle limit exceeded.");
            foreach (var (a, b, c) in tris)
            {
                faceTriangles.Add((face, a, b, c));
                if (useSmoothing)
                {
                    var faceNormal = Vector3.Cross(facePositions[b] - facePositions[a], facePositions[c] - facePositions[a]);
                    if (faceNormal.LengthSquared() > 1e-12f)
                    {
                        faceNormal = Vector3.Normalize(faceNormal);
                        AccumulateNormal(smoothAccum!, face.Refs[a].Position, face.SmoothingGroup, faceNormal);
                        AccumulateNormal(smoothAccum!, face.Refs[b].Position, face.SmoothingGroup, faceNormal);
                        AccumulateNormal(smoothAccum!, face.Refs[c].Position, face.SmoothingGroup, faceNormal);
                    }
                }
            }
        }
        var verts = new List<Vertex>(faceTriangles.Count * 3);
        var indices = new List<int>(faceTriangles.Count * 3);
        foreach (var (face, a, b, c) in faceTriangles)
        {
            EmitVertex(face, a);
            EmitVertex(face, b);
            EmitVertex(face, c);
        }
        return new Mesh(verts, indices);

        void EmitVertex(ObjFace face, int local)
        {
            var r = face.Refs[local];
            var position = positions[r.Position];
            var uv = r.Uv >= 0 && r.Uv < uvs.Count ? uvs[r.Uv] : Vector2.Zero;
            Vector3 normal;
            if (useSmoothing)
            {
                normal = smoothAccum!.TryGetValue((r.Position, face.SmoothingGroup), out var accum) && accum.LengthSquared() > 1e-12f ? Vector3.Normalize(accum) : Vector3.UnitY;
            }
            else
            {
                normal = r.Normal >= 0 && r.Normal < normals.Count ? normals[r.Normal] : Vector3.UnitY;
            }
            verts.Add(new Vertex(position, normal, uv, face.MaterialColor));
            indices.Add(verts.Count - 1);
        }
    }

    private static void AccumulateNormal(Dictionary<(int, int), Vector3> accum, int position, int group, Vector3 normal)
    {
        var key = (position, group);
        accum[key] = accum.TryGetValue(key, out var existing) ? existing + normal : normal;
    }

    /// <summary>Ear-clipping triangulation of a (possibly concave, non self-intersecting) planar face,
    /// returning local-index triangles. Projects onto the plane defined by the face's Newell normal.</summary>
    private static List<(int A, int B, int C)> Triangulate(Vector3[] facePositions)
    {
        var n = facePositions.Length;
        if (n < 3) throw new InvalidDataException("Degenerate OBJ face.");
        if (n == 3) return [(0, 1, 2)];
        var normal = Vector3.Zero;
        for (var i = 0; i < n; i++)
        {
            var cur = facePositions[i];
            var nxt = facePositions[(i + 1) % n];
            normal.X += (cur.Y - nxt.Y) * (cur.Z + nxt.Z);
            normal.Y += (cur.Z - nxt.Z) * (cur.X + nxt.X);
            normal.Z += (cur.X - nxt.X) * (cur.Y + nxt.Y);
        }
        if (normal.LengthSquared() < 1e-12f) throw new InvalidDataException("Degenerate OBJ face (zero area).");
        normal = Vector3.Normalize(normal);
        var arbitrary = MathF.Abs(normal.Y) < 0.99f ? Vector3.UnitY : Vector3.UnitX;
        var tangent = Vector3.Normalize(Vector3.Cross(arbitrary, normal));
        var bitangent = Vector3.Cross(normal, tangent);
        var pts = new Vector2[n];
        for (var i = 0; i < n; i++) pts[i] = new Vector2(Vector3.Dot(facePositions[i], tangent), Vector3.Dot(facePositions[i], bitangent));
        var area2 = 0f;
        for (var i = 0; i < n; i++) { var a = pts[i]; var b = pts[(i + 1) % n]; area2 += a.X * b.Y - b.X * a.Y; }
        var positiveWinding = area2 > 0f;
        var remaining = new List<int>(Enumerable.Range(0, n));
        var triangles = new List<(int, int, int)>(n - 2);
        var guard = 0;
        while (remaining.Count > 3)
        {
            if (guard++ > n * n + 16) throw new InvalidDataException("Self-intersecting or degenerate OBJ face.");
            var earFound = false;
            for (var k = 0; k < remaining.Count; k++)
            {
                var iPrev = remaining[(k - 1 + remaining.Count) % remaining.Count];
                var iCur = remaining[k];
                var iNext = remaining[(k + 1) % remaining.Count];
                var a = pts[iPrev];
                var b = pts[iCur];
                var c = pts[iNext];
                var cross = (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
                var convex = positiveWinding ? cross > 1e-9f : cross < -1e-9f;
                if (!convex) continue;
                var isEar = true;
                for (var m = 0; m < remaining.Count; m++)
                {
                    var idx = remaining[m];
                    if (idx == iPrev || idx == iCur || idx == iNext) continue;
                    if (PointInTriangle(pts[idx], a, b, c)) { isEar = false; break; }
                }
                if (!isEar) continue;
                triangles.Add((iPrev, iCur, iNext));
                remaining.RemoveAt(k);
                earFound = true;
                break;
            }
            if (!earFound) throw new InvalidDataException("Self-intersecting or degenerate OBJ face.");
        }
        triangles.Add((remaining[0], remaining[1], remaining[2]));
        return triangles;
    }

    private static bool PointInTriangle(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
    {
        var d1 = Cross(p, a, b);
        var d2 = Cross(p, b, c);
        var d3 = Cross(p, c, a);
        var hasNeg = d1 < 0f || d2 < 0f || d3 < 0f;
        var hasPos = d1 > 0f || d2 > 0f || d3 > 0f;
        return !(hasNeg && hasPos);
    }

    private static float Cross(Vector2 p, Vector2 a, Vector2 b) => (a.X - p.X) * (b.Y - p.Y) - (a.Y - p.Y) * (b.X - p.X);

    private static ObjVertexRef ParseRef(string token, int posCount, int uvCount, int normCount)
    {
        var parts = token.Split('/');
        var pos = ParseIndex(parts[0], posCount);
        var uv = parts.Length > 1 && parts[1].Length > 0 ? ParseIndex(parts[1], uvCount) : -1;
        var norm = parts.Length > 2 && parts[2].Length > 0 ? ParseIndex(parts[2], normCount) : -1;
        return new ObjVertexRef(pos, uv, norm);
    }

    private static int ParseIndex(string value, int count)
    {
        var n = int.Parse(value, CultureInfo.InvariantCulture);
        var i = n > 0 ? n - 1 : count + n;
        if ((uint)i >= (uint)count) throw new InvalidDataException("OBJ index out of range.");
        return i;
    }

    /// <summary>Resolves <paramref name="relativePath"/> against <see cref="ObjLoadOptions.AssetRoot"/>,
    /// rejecting any path whose canonicalized target escapes the root or passes through a symbolic
    /// link anywhere strictly below the root, independent of whether
    /// <see cref="ObjLoadOptions.OpenAsset"/> would find it.</summary>
    private static string ValidatedFullPath(ObjLoadOptions options, string relativePath)
    {
        var root = PathSafety.CanonicalizeRoot(options.AssetRoot);
        var rootWithSep = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(root, relativePath));
        if (!string.Equals(full, root, StringComparison.Ordinal) && !full.StartsWith(rootWithSep, StringComparison.Ordinal))
            throw new AssetPathRejectedException(relativePath, "Resolved asset path escapes the configured asset root.");
        var symlink = PathSafety.FindSymlinkComponent(root, full);
        if (symlink is not null)
            throw new AssetPathRejectedException(relativePath, $"Resolved asset path passes through a symbolic link: {symlink}");
        return full;
    }

    private static void LoadMtlLib(string filename, ObjLoadOptions options, Dictionary<string, ObjMaterialData> materials)
    {
        ValidatedFullPath(options, filename);
        using var stream = options.OpenAsset(filename) ?? throw new FileNotFoundException($"Material library '{filename}' was not found.", filename);
        using var reader = new StreamReader(stream);
        string? name = null;
        var diffuse = Vector3.One;
        var alpha = 1f;
        void Flush() { if (name is not null) materials[name] = new ObjMaterialData(new Vector4(diffuse, alpha)); }
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            var t = line.Trim();
            if (t.Length == 0 || t.StartsWith('#')) continue;
            var p = t.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            switch (p[0])
            {
                case "newmtl":
                    Flush();
                    name = p.Length > 1 ? p[1] : null;
                    diffuse = Vector3.One;
                    alpha = 1f;
                    break;
                case "Kd":
                    if (p.Length > 3) diffuse = new Vector3(float.Parse(p[1], CultureInfo.InvariantCulture), float.Parse(p[2], CultureInfo.InvariantCulture), float.Parse(p[3], CultureInfo.InvariantCulture));
                    break;
                case "Ka":
                    // Parsed for MTL-subset completeness; this renderer has no separate per-material
                    // ambient channel (ambient is a single global Scene.AmbientIntensity), so Ka is
                    // intentionally not applied to shading.
                    break;
                case "d":
                    if (p.Length > 1) alpha = float.Parse(p[1], CultureInfo.InvariantCulture);
                    break;
                case "Tr":
                    if (p.Length > 1) alpha = 1f - float.Parse(p[1], CultureInfo.InvariantCulture);
                    break;
                case "map_Kd":
                    if (p.Length > 1) ValidatedFullPath(options, p[^1]);
                    break;
            }
        }
        Flush();
    }

    private readonly record struct ObjVertexRef(int Position, int Uv, int Normal);
    private sealed record ObjFace(ObjVertexRef[] Refs, int SmoothingGroup, Vector4 MaterialColor);
    private sealed record ObjMaterialData(Vector4 DiffuseColor);
}

/// <summary>A retained-mode <see cref="Control"/> that renders a <see cref="ThreeD.Scene"/> with <see cref="SoftwareRenderer3D"/> into an off-screen pixel surface and presents it via the negotiated image protocol.</summary>
[System.Diagnostics.CodeAnalysis.Experimental("DOTTUI002")]
public sealed class SceneView : Control
{
    /// <summary>The scene to render; when null, nothing is drawn.</summary>
    public Scene? Scene { get; init; }
    /// <summary>The camera the scene is rendered through.</summary>
    public Camera Camera { get; init; } = new();
    /// <summary>The image protocol used to present the rendered surface, or <see cref="ImageProtocol.Auto"/> to negotiate one from terminal capabilities.</summary>
    public ImageProtocol Protocol { get; init; } = ImageProtocol.Auto;

    private readonly SoftwareRenderer3D _renderer = new();

    /// <summary>Renders <see cref="Scene"/> through <see cref="Camera"/> into a pixel surface sized to the control's bounds and submits it as an image layer.</summary>
    protected override void RenderCore(Frame frame)
    {
        if (Scene is null || Bounds.Width <= 0 || Bounds.Height <= 0) return;
        var caps = Application.Capabilities;
        var cellPixelWidth = caps is { CellPixelWidth: > 0 } ? caps.CellPixelWidth : 8;
        var cellPixelHeight = caps is { CellPixelHeight: > 0 } ? caps.CellPixelHeight : 16;
        using var surface = new PixelSurface(checked(Bounds.Width * cellPixelWidth), checked(Bounds.Height * cellPixelHeight));
        surface.Clear(0, 0, 0, 255);
        _renderer.Render(Scene, Camera, surface);
        var presenterId = ImageProtocolNegotiator.Negotiate(Protocol, caps);
        var key = $"scene:{GetHashCode():x8}:{Bounds.X},{Bounds.Y},{Bounds.Width}x{Bounds.Height}";
        frame.SubmitLayer(new PixelLease(key, Bounds, surface, presenterId));
    }
}
