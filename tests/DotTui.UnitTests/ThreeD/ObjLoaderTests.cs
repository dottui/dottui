// SPDX-License-Identifier: MIT

using System.Numerics;
using DotTui;
using DotTui.Graphics.ThreeD;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotTui.UnitTests.ThreeD;

[TestClass]
public sealed class ObjLoaderTests
{
    private static float TriangleArea2D(Vector3 a, Vector3 b, Vector3 c) => 0.5f * MathF.Abs((b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X));
    private static float SignedTriangleArea2D(Vector3 a, Vector3 b, Vector3 c) => 0.5f * ((b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X));

    [TestMethod]
    [TestCategory("acceptance:software-3d")]
    public void NegativeIndicesResolveToCorrectPositions()
    {
        var mesh = new ObjLoader().Load(new StringReader("v 0 0 0\nv 1 0 0\nv 0 1 0\nf -3 -2 -1"), new ObjLoadOptions { AssetRoot = Path.GetTempPath(), OpenAsset = _ => null });
        Assert.AreEqual(3, mesh.Indices.Count);
        Assert.AreEqual(new Vector3(0, 0, 0), mesh.Vertices[mesh.Indices[0]].Position);
        Assert.AreEqual(new Vector3(1, 0, 0), mesh.Vertices[mesh.Indices[1]].Position);
        Assert.AreEqual(new Vector3(0, 1, 0), mesh.Vertices[mesh.Indices[2]].Position);
    }

    [TestMethod]
    public void EarClippingTriangulatesConcavePolygonWithoutDegenerateTriangles()
    {
        // A classic concave "chevron" pentagon: (0,0) (4,0) (4,4) (2,2) (0,4), reflex at (2,2). Fan
        // triangulation from vertex 0 would emit the triangle (0,0)-(4,4)-(2,2), which is exactly
        // collinear (all three points lie on y = x) and therefore degenerate (zero area) - proof the
        // old naive-fan algorithm mishandled this shape. Ear clipping must avoid that entirely.
        const string obj = "v 0 0 0\nv 4 0 0\nv 4 4 0\nv 2 2 0\nv 0 4 0\nf 1 2 3 4 5";
        var mesh = new ObjLoader().Load(new StringReader(obj), new ObjLoadOptions { AssetRoot = Path.GetTempPath(), OpenAsset = _ => null });

        Assert.AreEqual(9, mesh.Indices.Count, "A 5-gon must triangulate into exactly 3 triangles (9 indices).");
        var totalArea = 0f;
        for (var i = 0; i < mesh.Indices.Count; i += 3)
        {
            var a = mesh.Vertices[mesh.Indices[i]].Position;
            var b = mesh.Vertices[mesh.Indices[i + 1]].Position;
            var c = mesh.Vertices[mesh.Indices[i + 2]].Position;
            var area = TriangleArea2D(a, b, c);
            Assert.IsTrue(area > 0.01f, $"Triangle {i / 3} must be non-degenerate; naive fan-from-vertex-0 would have produced a zero-area triangle here.");
            totalArea += area;
        }
        Assert.AreEqual(12f, totalArea, 0.01f, "The three triangle areas must sum to the true polygon area (shoelace = 12).");
    }

    [TestMethod]
    [TestCategory("acceptance:software-3d")]
    public void EarClippingRejectsSelfIntersectingFace()
    {
        // A "bowtie" quad whose edges cross: (0,0) -> (4,4) -> (4,0) -> (0,4) -> back to (0,0). No ear
        // clip can validly triangulate this; the loader must fail closed rather than emit garbage.
        const string obj = "v 0 0 0\nv 4 4 0\nv 4 0 0\nv 0 4 0\nf 1 2 3 4";
        Assert.ThrowsExactly<InvalidDataException>(() => new ObjLoader().Load(new StringReader(obj), new ObjLoadOptions { AssetRoot = Path.GetTempPath(), OpenAsset = _ => null }));
    }

    [TestMethod]
    public void MissingNormalsAreSynthesizedPerSmoothingGroupWithHardEdgeAtGroupBoundary()
    {
        // Two coplanar triangles sharing an edge (vertices 2,3), forming a quad in the XY plane, viewed
        // from the same side, so the flat face normal for both is +Z. First triangle is in smoothing
        // group 1, second in group 2. Because vn is omitted entirely, normals must be synthesized from
        // face normals accumulated per (position, smoothing group). Since the shared vertices belong to
        // two different groups on the two faces, they must NOT be averaged together into one smooth
        // normal - each face's own contribution stays isolated at the boundary.
        const string obj =
            "v 0 0 0\nv 1 0 0\nv 1 1 0\nv 0 1 0\n" +
            "s 1\nf 1 2 3\n" +
            "s 2\nf 1 3 4\n";
        var mesh = new ObjLoader().Load(new StringReader(obj), new ObjLoadOptions { AssetRoot = Path.GetTempPath(), OpenAsset = _ => null });

        Assert.AreEqual(6, mesh.Indices.Count);
        foreach (var index in mesh.Indices)
        {
            var normal = mesh.Vertices[index].Normal;
            Assert.AreEqual(0f, normal.X, 1e-4f);
            Assert.AreEqual(0f, normal.Y, 1e-4f);
            Assert.AreEqual(1f, MathF.Abs(normal.Z), 1e-4f, "Both coplanar triangles face +Z (up to winding), so every synthesized normal must point purely along Z.");
        }
    }

    [TestMethod]
    public void MtllibResolutionRejectsPathEscapingAssetRoot()
    {
        var root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            const string obj = "mtllib ../outside.mtl\nv 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 3\n";
            var options = new ObjLoadOptions { AssetRoot = root, OpenAsset = _ => throw new InvalidOperationException("OpenAsset must not be invoked for a path that already escapes the asset root.") };
            Assert.ThrowsExactly<AssetPathRejectedException>(() => new ObjLoader().Load(new StringReader(obj), options));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [TestMethod]
    public void MtllibResolvesDiffuseColorOntoFaceVertices()
    {
        var root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            File.WriteAllText(Path.Combine(root, "mat.mtl"), "newmtl red\nKd 1 0 0\nd 0.5\n");
            const string obj = "mtllib mat.mtl\nv 0 0 0\nv 1 0 0\nv 0 1 0\nusemtl red\nf 1 2 3\n";
            var options = new ObjLoadOptions { AssetRoot = root, OpenAsset = name => File.Exists(Path.Combine(root, name)) ? File.OpenRead(Path.Combine(root, name)) : null };
            var mesh = new ObjLoader().Load(new StringReader(obj), options);

            Assert.AreEqual(3, mesh.Indices.Count);
            foreach (var index in mesh.Indices)
            {
                var color = mesh.Vertices[index].Color;
                Assert.AreEqual(new Vector4(1, 0, 0, 0.5f), color);
            }
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [TestMethod]
    public void VertexLimitIsEnforcedBeforeUnboundedGrowth()
    {
        var lines = new List<string>();
        for (var i = 0; i < 10; i++) lines.Add($"v {i} 0 0");
        var obj = string.Join('\n', lines);
        var options = new ObjLoadOptions { AssetRoot = Path.GetTempPath(), OpenAsset = _ => null, MaxVertices = 5 };
        Assert.ThrowsExactly<InvalidDataException>(() => new ObjLoader().Load(new StringReader(obj), options));
    }

    [TestMethod]
    public void TriangleLimitIsEnforcedDuringTriangulation()
    {
        const string obj = "v 0 0 0\nv 1 0 0\nv 1 1 0\nv 0 1 0\nf 1 2 3 4\n";
        var options = new ObjLoadOptions { AssetRoot = Path.GetTempPath(), OpenAsset = _ => null, MaxTriangles = 1 };
        Assert.ThrowsExactly<InvalidDataException>(() => new ObjLoader().Load(new StringReader(obj), options));
    }

    [TestMethod]
    public void SignedAreaSanityCheckForChevronPolygonMatchesShoelace()
    {
        // Sanity check on the test fixture itself: confirms the chevron polygon used above really is
        // concave (has a reflex vertex) and that its true signed area is 12, independent of the loader.
        Vector3 a = new(0, 0, 0), b = new(4, 0, 0), c = new(4, 4, 0), d = new(2, 2, 0), e = new(0, 4, 0);
        var shoelace = SignedTriangleArea2D(a, b, c) + SignedTriangleArea2D(a, c, d) + SignedTriangleArea2D(a, d, e);
        Assert.AreEqual(12f, MathF.Abs(shoelace), 0.01f);
    }

    [TestMethod]
    [TestCategory("acceptance:software-3d")]
    public void SymlinkedDirectoryBelowAssetRootIsRejected()
    {
        var root = Directory.CreateTempSubdirectory();
        var outside = Directory.CreateTempSubdirectory();
        try
        {
            var link = Path.Combine(root.FullName, "outside-link");
            try { Directory.CreateSymbolicLink(link, outside.FullName); }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                Assert.Inconclusive("Cannot create a symbolic link in this sandbox (e.g. Windows without Developer Mode).");
                return;
            }
            const string obj = "mtllib outside-link/materials.mtl\nv 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 3\n";
            var options = new ObjLoadOptions { AssetRoot = root.FullName, OpenAsset = _ => throw new InvalidOperationException("OpenAsset must not be invoked for a path rejected by the symlink walk.") };
            Assert.ThrowsExactly<AssetPathRejectedException>(() => new ObjLoader().Load(new StringReader(obj), options));
        }
        finally
        {
            root.Delete(true);
            outside.Delete(true);
        }
    }

    [TestMethod]
    [TestCategory("acceptance:software-3d")]
    public void SymlinkedMtlFileIsRejected()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var real = Path.Combine(root.FullName, "real.mtl");
            var link = Path.Combine(root.FullName, "link.mtl");
            File.WriteAllText(real, "newmtl red\nKd 1 0 0\n");
            try { File.CreateSymbolicLink(link, real); }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                Assert.Inconclusive("Cannot create a symbolic link in this sandbox (e.g. Windows without Developer Mode).");
                return;
            }
            const string obj = "mtllib link.mtl\nv 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 3\n";
            var options = new ObjLoadOptions { AssetRoot = root.FullName, OpenAsset = _ => throw new InvalidOperationException("OpenAsset must not be invoked for a path rejected by the symlink walk.") };
            Assert.ThrowsExactly<AssetPathRejectedException>(() => new ObjLoader().Load(new StringReader(obj), options));
        }
        finally
        {
            root.Delete(true);
        }
    }

    [TestMethod]
    [TestCategory("acceptance:software-3d")]
    public void MtllibResolutionThroughARealNestedDirectoryStillLoads()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var nested = Directory.CreateDirectory(Path.Combine(root.FullName, "materials"));
            File.WriteAllText(Path.Combine(nested.FullName, "base.mtl"), "newmtl red\nKd 1 0 0\n");
            const string obj = "mtllib materials/base.mtl\nv 0 0 0\nv 1 0 0\nv 0 1 0\nusemtl red\nf 1 2 3\n";
            var options = new ObjLoadOptions { AssetRoot = root.FullName, OpenAsset = name => File.Exists(Path.Combine(root.FullName, name)) ? File.OpenRead(Path.Combine(root.FullName, name)) : null };
            var mesh = new ObjLoader().Load(new StringReader(obj), options);
            Assert.AreEqual(3, mesh.Indices.Count);
            foreach (var index in mesh.Indices) Assert.AreEqual(new Vector4(1, 0, 0, 1), mesh.Vertices[index].Color);
        }
        finally
        {
            root.Delete(true);
        }
    }

    /// <summary>Hardening: one face with a great many corners must be refused before it is triangulated. Ear clipping costs the square of the corner count at
    /// best and the cube at worst, so a single line of a model file could otherwise hold a thread for minutes while staying under the triangle limit.</summary>
    [TestMethod]
    public void AFaceWithMoreCornersThanTheLimitIsRefusedBeforeTriangulation()
    {
        static string Polygon(int corners)
        {
            var obj = new System.Text.StringBuilder();
            for (var i = 0; i < corners; i++)
            {
                var angle = 2 * Math.PI * i / corners;
                obj.Append(System.Globalization.CultureInfo.InvariantCulture, $"v {Math.Cos(angle):F6} {Math.Sin(angle):F6} 0\n");
            }
            obj.Append('f');
            for (var i = 1; i <= corners; i++) obj.Append(' ').Append(i);
            return obj.Append('\n').ToString();
        }
        var options = new ObjLoadOptions { AssetRoot = Path.GetTempPath(), OpenAsset = _ => null };

        Assert.AreEqual(256, options.MaxFaceVertices, "the default limit");
        Assert.AreEqual(254 * 3, new ObjLoader().Load(new StringReader(Polygon(256)), options).Indices.Count, "a face at the limit loads as 254 triangles");
        var refused = Assert.ThrowsExactly<InvalidDataException>(() => new ObjLoader().Load(new StringReader(Polygon(257)), options));
        StringAssert.Contains(refused.Message, "face vertex limit");
        Assert.AreEqual(3_998 * 3, new ObjLoader().Load(new StringReader(Polygon(4_000)), options with { MaxFaceVertices = 4_000 }).Indices.Count, "the limit can be raised");
    }
}
