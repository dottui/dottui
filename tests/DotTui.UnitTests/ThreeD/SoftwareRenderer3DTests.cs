// SPDX-License-Identifier: MIT

using System.Numerics;
using DotTui.Graphics;
using DotTui.Graphics.ThreeD;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotTui.UnitTests.ThreeD;

[TestClass]
public sealed class SoftwareRenderer3DTests
{
    // Orthographic-style projection (w == 1 always) used for tests that don't need to exercise the
    // perspective-divide/near-plane-behind-camera edge case: x/y pass through unchanged, z is remapped
    // from view-space distance [1,10] (camera at the origin, looking down -Z) to clip-space [0,1].
    private static Matrix4x4 OrthoProjection()
    {
        const float a = -1f / 9f;
        const float b = -1f / 9f;
        return new Matrix4x4(
            1, 0, 0, 0,
            0, 1, 0, 0,
            0, 0, a, 0,
            0, 0, b, 1);
    }

    // Real perspective projection (RH, camera looks down -Z), row-vector convention: clip.w == -viewZ,
    // so a vertex behind the camera (viewZ > 0) yields a non-positive w before clipping removes it.
    private static Matrix4x4 PerspectiveProjection(float near, float far)
    {
        var a = -far / (far - near);
        var b = far * near / (near - far);
        return new Matrix4x4(
            1, 0, 0, 0,
            0, 1, 0, 0,
            0, 0, a, -1,
            0, 0, b, 0);
    }

    private static Vertex V(Vector3 pos, Vector3 normal) => new(pos, normal, Vector2.Zero, Vector4.One);

    private static SceneNode TriangleNode(Vector3 a, Vector3 b, Vector3 c, Material material, Vector3? normal = null)
    {
        var n = normal ?? Vector3.UnitZ;
        var mesh = new Mesh([V(a, n), V(b, n), V(c, n)], [0, 1, 2]);
        return new SceneNode { Mesh = mesh, Material = material };
    }

    private static bool IsBackground(PixelSurface surface, int x, int y)
    {
        var row = surface.GetRow(y);
        return row[x * 4] == 0 && row[x * 4 + 1] == 0 && row[x * 4 + 2] == 0 && row[x * 4 + 3] == 0;
    }

    // PixelSurface rents its backing array from ArrayPool<byte>.Shared without clearing it (a known,
    // separately-owned defect - see Graphics.cs's PixelSurface constructor); under parallel test
    // execution a freshly constructed surface can otherwise observe another test's leftover bytes.
    // Every surface used by these tests is explicitly zeroed immediately after construction so
    // "background" assertions are deterministic regardless of ArrayPool reuse/test ordering.
    private static PixelSurface NewSurface(int width, int height)
    {
        var surface = new PixelSurface(width, height);
        surface.Clear(0, 0, 0, 0);
        return surface;
    }

    [TestMethod]
    [TestCategory("acceptance:software-3d")]
    public void FrontFacingTriangleFillsInteriorPixels()
    {
        using var surface = NewSurface(16, 16);
        var scene = new Scene();
        var material = new Material { Color = new Vector4(1, 0, 0, 1), Unlit = true };
        // CCW as seen by a camera at the origin looking down -Z: front-facing.
        scene.Add(TriangleNode(new Vector3(-1, -1, -5), new Vector3(1, -1, -5), new Vector3(0, 1, -5), material));
        var camera = new Camera { View = Matrix4x4.Identity, Projection = OrthoProjection() };
        new SoftwareRenderer3D().Render(scene, camera, surface);

        Assert.IsFalse(IsBackground(surface, 8, 8), "Center of the triangle should be filled, not background.");
        var row = surface.GetRow(8);
        Assert.AreEqual(255, row[8 * 4], "Filled pixel should carry the material's red channel.");
        Assert.IsTrue(IsBackground(surface, 0, 0), "Corner outside the triangle should remain background.");
    }

    [TestMethod]
    [TestCategory("acceptance:software-3d")]
    public void DepthTestKeepsNearerOccludingTriangle()
    {
        using var surface = NewSurface(16, 16);
        var scene = new Scene();
        var far = new Material { Color = new Vector4(1, 0, 0, 1), Unlit = true };
        var near = new Material { Color = new Vector4(0, 1, 0, 1), Unlit = true };
        // Far (red) triangle added first, nearer (green) triangle added second with identical XY
        // footprint: the depth test - not draw order - must decide the winner.
        scene.Add(TriangleNode(new Vector3(-1, -1, -8), new Vector3(1, -1, -8), new Vector3(0, 1, -8), far));
        scene.Add(TriangleNode(new Vector3(-1, -1, -3), new Vector3(1, -1, -3), new Vector3(0, 1, -3), near));
        var camera = new Camera { View = Matrix4x4.Identity, Projection = OrthoProjection() };
        new SoftwareRenderer3D().Render(scene, camera, surface);

        var row = surface.GetRow(8);
        Assert.AreEqual(0, row[8 * 4], "Red channel should be zero: the nearer green triangle must win the depth test.");
        Assert.AreEqual(255, row[8 * 4 + 1], "Green channel should be full: the nearer triangle occludes the farther one.");
    }

    [TestMethod]
    public void BackfaceCullingSkipsTriangleFacingAway()
    {
        using var surface = NewSurface(16, 16);
        var scene = new Scene();
        var material = new Material { Color = new Vector4(1, 0, 0, 1), Unlit = true };
        // Same triangle as the front-facing test but with b/c swapped: winding reversed -> back-facing.
        scene.Add(TriangleNode(new Vector3(-1, -1, -5), new Vector3(0, 1, -5), new Vector3(1, -1, -5), material));
        var camera = new Camera { View = Matrix4x4.Identity, Projection = OrthoProjection() };
        new SoftwareRenderer3D().Render(scene, camera, surface);

        Assert.IsTrue(IsBackground(surface, 8, 8), "A back-facing triangle must be culled and leave the surface untouched.");
    }

    [TestMethod]
    [TestCategory("acceptance:software-3d")]
    public void NearPlaneStraddlingTriangleClipsWithoutNaNAndFillsPartially()
    {
        using var surface = NewSurface(32, 32);
        var scene = new Scene();
        var material = new Material { Color = new Vector4(1, 1, 1, 1), Unlit = true };
        // One vertex is behind the camera (z = +2, so clip.w < 0 before clipping); the other two are
        // safely in front. The old Transform() would have divided by a non-positive w and propagated
        // NaN into the pixel loop; the fixed pipeline must clip this away entirely before any divide.
        scene.Add(TriangleNode(new Vector3(-3, -3, -5), new Vector3(3, -3, -5), new Vector3(0, 3, 2), material));
        var camera = new Camera(0.1f, 100f) { View = Matrix4x4.Identity, Projection = PerspectiveProjection(0.1f, 100f) };
        new SoftwareRenderer3D().Render(scene, camera, surface);

        var filled = 0;
        for (var y = 0; y < surface.Height; y++)
        {
            var row = surface.GetRow(y);
            for (var x = 0; x < surface.Width; x++)
            {
                var a = row[x * 4 + 3];
                Assert.IsTrue(a is 0 or 255, "Alpha byte must be a clamped, finite value, never a NaN-derived byte.");
                if (a != 0) filled++;
            }
        }
        Assert.IsTrue(filled > 0, "Clipping should still leave a sensible partial fill near the surviving front vertices.");
        Assert.IsTrue(filled < surface.Width * surface.Height, "The clipped-away portion behind the camera must not be filled.");
    }

    [TestMethod]
    public void LambertLightingDarkensFaceAngledAwayFromLight()
    {
        var scene = new Scene { AmbientIntensity = 0f };
        scene.DirectionalLights.Add(new DirectionalLight(new Vector3(0, 0, -1), Vector3.One, 1f));
        var camera = new Camera { View = Matrix4x4.Identity, Projection = OrthoProjection() };
        var material = new Material { Color = Vector4.One };

        using var litSurface = NewSurface(8, 8);
        var litScene = new Scene { AmbientIntensity = 0f };
        litScene.DirectionalLights.Add(new DirectionalLight(new Vector3(0, 0, -1), Vector3.One, 1f));
        litScene.Add(TriangleNode(new Vector3(-2, -2, -5), new Vector3(2, -2, -5), new Vector3(0, 2, -5), material, normal: Vector3.UnitZ));
        new SoftwareRenderer3D().Render(litScene, camera, litSurface);

        using var darkSurface = NewSurface(8, 8);
        var darkScene = new Scene { AmbientIntensity = 0f };
        darkScene.DirectionalLights.Add(new DirectionalLight(new Vector3(0, 0, -1), Vector3.One, 1f));
        darkScene.Add(TriangleNode(new Vector3(-2, -2, -5), new Vector3(2, -2, -5), new Vector3(0, 2, -5), material, normal: -Vector3.UnitZ));
        new SoftwareRenderer3D().Render(darkScene, camera, darkSurface);

        var litRow = litSurface.GetRow(4);
        var darkRow = darkSurface.GetRow(4);
        Assert.IsTrue(litRow[4 * 4] > 200, "A face whose normal points at the light should be brightly lit.");
        Assert.AreEqual(0, darkRow[4 * 4], "A face whose normal points away from the light gets no diffuse term and no ambient, so it stays black.");
    }

    [TestMethod]
    public void SceneNodeNestingBeyond256LevelsThrows()
    {
        var scene = new Scene();
        var root = new SceneNode();
        scene.Add(root);
        var current = root;
        Assert.ThrowsExactly<SceneDepthExceededException>(() =>
        {
            for (var i = 0; i < 300; i++)
            {
                var child = new SceneNode();
                current.Add(child);
                current = child;
            }
        });
    }

    [TestMethod]
    public void SceneNodeDepthLimitAllowsExactlyTheBoundaryAndRejectsOneMore()
    {
        // root is attached at Depth 1; 255 more Add calls reach exactly Depth 256 (the limit) and must
        // all succeed. One further Add would make Depth 257 and must be rejected.
        var scene = new Scene();
        var root = new SceneNode();
        scene.Add(root);
        var current = root;
        for (var i = 0; i < 255; i++)
        {
            var child = new SceneNode();
            current.Add(child);
            current = child;
        }
        var oneTooDeep = new SceneNode();
        Assert.ThrowsExactly<SceneDepthExceededException>(() => current.Add(oneTooDeep));
    }
}
