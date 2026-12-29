// ---------------------------------------------------------------------------
// AvatarIssue23FbxArchiveTests.cs
//
// Issue 23 (Meta3D Runtime Avatar System) test coverage for:
//   1. FbxBinaryParser        - synthetic binary FBX v7500 (64-bit) + v7400 (32-bit),
//                               raw + zlib arrays, scalar/string properties,
//                               error paths (bad magic, bad version, truncation).
//   2. FbxImporter            - end-to-end import of the synthetic FBX on the main
//                               thread (EditMode safe) with ownership cleanup.
//   3. AvatarArchiveService   - ZIP extraction/classification, smallest-FBX rule,
//                               path-traversal sanitization, error paths, CleanUp.
//   4. RealtimeMovementPayloadJson - wire-format compatibility:
//                               flat (px/py/pz + avatarCode, dedicated server) and
//                               nested (position/rotation + avatarId, client Build).
//
// The synthetic FBX builder writes the same binary layout the real Meta3D
// products use (header + 64-bit records + zlib-deflated arrays + null sentinel);
// it was cross-checked against the real product archives.
// ---------------------------------------------------------------------------
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Network_A.Avatar;
using Network_A.GameIntegration.Movement;

// Disambiguate from UnityEngine.CompressionLevel (texture compression enum).
using CompressionLevel = System.IO.Compression.CompressionLevel;

namespace Network_A.Avatar.Tests
{
    #region Synthetic binary FBX builder

    /// <summary>
    /// Builds minimal, structurally realistic binary FBX files in memory.
    /// Record layout matches FbxBinaryParser expectations (verified against the
    /// real product files): "Kaydara FBX Binary  " + 00 1A 00 + u32 version,
    /// then records with (endOffset, propertyCount, propertyListLen) either in
    /// 64-bit (v>=7500) or 32-bit (v<7500) form, properties, nested children and
    /// a 13-byte null sentinel.
    /// </summary>
    static class SyntheticFbx
    {
        public sealed class Node
        {
            public string Name;
            public readonly List<object> Props = new List<object>();
            public readonly List<Node> Children = new List<Node>();

            public Node P(params object[] props) { Props.AddRange(props); return this; }
            public Node C(Node child) { Children.Add(child); return this; }
        }

        /// <summary>Array property ('f','d','l','i','b'); raw or zlib encoded.</summary>
        public sealed class PropArray
        {
            public char Type;
            public bool Zlib;
            public uint Count;
            public byte[] RawLe;   // uncompressed little-endian element bytes
        }

        public static PropArray DRaw(params double[] values) =>
            new PropArray { Type = 'd', Count = (uint)values.Length, RawLe = EncodeLe(values) };

        public static PropArray IRaw(params int[] values) =>
            new PropArray { Type = 'i', Count = (uint)values.Length, RawLe = EncodeLe(values) };

        public static PropArray IZlib(params int[] values) =>
            new PropArray { Type = 'i', Count = (uint)values.Length, Zlib = true, RawLe = EncodeLe(values) };

        static byte[] EncodeLe(double[] v)
        {
            var b = new byte[v.Length * 8];
            for (int i = 0; i < v.Length; i++) Array.Copy(BitConverter.GetBytes(v[i]), 0, b, i * 8, 8);
            return b;
        }

        static byte[] EncodeLe(int[] v)
        {
            var b = new byte[v.Length * 4];
            for (int i = 0; i < v.Length; i++) Array.Copy(BitConverter.GetBytes(v[i]), 0, b, i * 4, 4);
            return b;
        }

        /// <summary>
        /// Builds a minimal FBX scene containing one quad mesh (4 control points,
        /// one 4-gon polygon) plus a Model and OO connections - the same object
        /// shapes the real Meta3D product files use.
        /// </summary>
        public static byte[] BuildQuadFbx(uint version)
        {
            // Quad: control points (0,0,0) (1,0,0) (1,1,0) (0,1,0); polygon [0,1,2,3]
            // with the last index encoded as -(v+1) = -4.
            Node vertices = new Node { Name = "Vertices" }
                .P(DRaw(0.0, 0.0, 0.0, 1.0, 0.0, 0.0, 1.0, 1.0, 0.0, 0.0, 1.0, 0.0));
            Node polygonVertexIndex = new Node { Name = "PolygonVertexIndex" }
                .P(IZlib(0, 1, 2, -4));
            Node geometryVersion = new Node { Name = "GeometryVersion" }.P(101);

            Node geometry = new Node { Name = "Geometry" }
                .P(200L, "TestModel\0\0TestQuad", "Mesh")
                .C(vertices)
                .C(polygonVertexIndex)
                .C(geometryVersion);

            Node model = new Node { Name = "Model" }
                .P(100L, "TestModel\0\0TestModel", "Mesh");

            Node connections = new Node { Name = "Connections" }
                .C(new Node { Name = "C" }.P("OO", 100L, 0L))       // Model -> scene root
                .C(new Node { Name = "C" }.P("OO", 200L, 100L));    // Geometry -> Model

            Node headerExtension = new Node { Name = "FBXHeaderExtension" }
                .C(new Node { Name = "FBXHeaderVersion" }.P(1003))
                .C(new Node { Name = "Creator" }.P("AvatarIssue23Tests"));

            Node globalSettings = new Node { Name = "GlobalSettings" }
                .C(new Node { Name = "UpAxis" }.P(1))
                .C(new Node { Name = "UpAxisSign" }.P(1))
                .C(new Node { Name = "UnitScaleFactor" }.P(1.0));

            Node objects = new Node { Name = "Objects" }
                .C(geometry)
                .C(model);

            return Build(version, headerExtension, globalSettings, objects, connections);
        }

        /// <summary>
        /// Same quad scene as <see cref="BuildQuadFbx"/> plus one material and two
        /// texture references (diffuse + normal) that point at a scan-folder name.
        /// The archive ships a renamed copy, exercising fuzzy basename resolution.
        /// </summary>
        public static byte[] BuildTexturedQuadFbx(
            uint version,
            string diffuseRelative, string diffuseAbsolute,
            string normalRelative, string normalAbsolute)
        {
            Node vertices = new Node { Name = "Vertices" }
                .P(DRaw(0.0, 0.0, 0.0, 1.0, 0.0, 0.0, 1.0, 1.0, 0.0, 0.0, 1.0, 0.0));
            Node polygonVertexIndex = new Node { Name = "PolygonVertexIndex" }
                .P(IZlib(0, 1, 2, -4));

            Node geometry = new Node { Name = "Geometry" }
                .P(200L, "TestModel\0\0TestQuad", "Mesh")
                .C(vertices)
                .C(polygonVertexIndex);

            Node model = new Node { Name = "Model" }
                .P(100L, "TestModel\0\0TestModel", "Mesh");

            Node material = new Node { Name = "Material" }
                .P(300L, "TestMaterial\0\0Material", "")
                .C(new Node { Name = "Properties70" }
                    .C(new Node { Name = "P" }
                        .P("DiffuseColor", "Color", "", "A", 0.5, 0.5, 0.5)));

            Node diffuseTexture = new Node { Name = "Texture" }
                .P(400L, "scan_diffuse\0\0Texture", "")
                .C(new Node { Name = "FileName" }.P(diffuseAbsolute))
                .C(new Node { Name = "RelativeFilename" }.P(diffuseRelative));

            Node normalTexture = new Node { Name = "Texture" }
                .P(401L, "scan_normal\0\0Texture", "")
                .C(new Node { Name = "FileName" }.P(normalAbsolute))
                .C(new Node { Name = "RelativeFilename" }.P(normalRelative));

            Node diffuseVideo = new Node { Name = "Video" }.P(500L, "scan_diffuse\0\0Video", "Clip");
            Node normalVideo = new Node { Name = "Video" }.P(501L, "scan_normal\0\0Video", "Clip");

            Node connections = new Node { Name = "Connections" }
                .C(new Node { Name = "C" }.P("OO", 100L, 0L))          // Model -> scene root
                .C(new Node { Name = "C" }.P("OO", 200L, 100L))         // Geometry -> Model
                .C(new Node { Name = "C" }.P("OO", 300L, 100L))         // Material -> Model
                .C(new Node { Name = "C" }.P("OP", 400L, 300L, "DiffuseColor"))
                .C(new Node { Name = "C" }.P("OP", 401L, 300L, "NormalMap"))
                .C(new Node { Name = "C" }.P("OO", 500L, 400L))         // Video -> Texture
                .C(new Node { Name = "C" }.P("OO", 501L, 401L));

            Node globalSettings = new Node { Name = "GlobalSettings" }
                .C(new Node { Name = "UpAxis" }.P(1))
                .C(new Node { Name = "UpAxisSign" }.P(1))
                .C(new Node { Name = "UnitScaleFactor" }.P(1.0));

            Node objects = new Node { Name = "Objects" }
                .C(geometry)
                .C(model)
                .C(material)
                .C(diffuseTexture)
                .C(normalTexture)
                .C(diffuseVideo)
                .C(normalVideo);

            return Build(version, globalSettings, objects, connections);
        }

        /// <summary>Serializes top-level records into a complete FBX file.</summary>
        public static byte[] Build(uint version, params Node[] topRecords)
        {
            bool is64 = version >= 7500;
            var buf = new List<byte>(2048);

            foreach (char c in "Kaydara FBX Binary  ") buf.Add((byte)c);
            buf.Add(0x00); buf.Add(0x1A); buf.Add(0x00);
            buf.AddRange(BitConverter.GetBytes(version));

            foreach (Node record in topRecords) WriteRecord(buf, record, is64);

            for (int i = 0; i < 13; i++) buf.Add(0); // top-level null sentinel
            return buf.ToArray();
        }

        static void WriteRecord(List<byte> buf, Node node, bool is64)
        {
            // buf contains the 27-byte FBX header already, so the absolute file
            // offset of any position equals its index in buf.
            int endOffsetPos = buf.Count;
            WriteUInt(buf, 0UL, is64);                                    // endOffset (patched)
            WriteUInt(buf, (ulong)node.Props.Count, is64);                // propertyCount
            int propLenPos = buf.Count;
            WriteUInt(buf, 0UL, is64);                                    // propertyListLen (patched)

            byte[] name = Encoding.ASCII.GetBytes(node.Name);
            buf.Add((byte)name.Length);
            buf.AddRange(name);

            int propsStart = buf.Count;
            foreach (object prop in node.Props) WriteProperty(buf, prop);
            Patch(buf, propLenPos, (ulong)(buf.Count - propsStart), is64);

            if (node.Children.Count > 0)
            {
                foreach (Node child in node.Children) WriteRecord(buf, child, is64);
                for (int i = 0; i < 13; i++) buf.Add(0); // nested null sentinel
            }

            Patch(buf, endOffsetPos, (ulong)buf.Count, is64);
        }

        static void WriteUInt(List<byte> buf, ulong value, bool is64)
        {
            if (is64) buf.AddRange(BitConverter.GetBytes(value));
            else buf.AddRange(BitConverter.GetBytes((uint)value));
        }

        static void Patch(List<byte> buf, int pos, ulong value, bool is64)
        {
            byte[] b = is64 ? BitConverter.GetBytes(value) : BitConverter.GetBytes((uint)value);
            for (int i = 0; i < b.Length; i++) buf[pos + i] = b[i];
        }

        static void WriteProperty(List<byte> buf, object prop)
        {
            if (prop is int i32)
            {
                buf.Add((byte)'I');
                buf.AddRange(BitConverter.GetBytes(i32));
            }
            else if (prop is long i64)
            {
                buf.Add((byte)'L');
                buf.AddRange(BitConverter.GetBytes(i64));
            }
            else if (prop is double f64)
            {
                buf.Add((byte)'D');
                buf.AddRange(BitConverter.GetBytes(f64));
            }
            else if (prop is float f32)
            {
                buf.Add((byte)'F');
                buf.AddRange(BitConverter.GetBytes(f32));
            }
            else if (prop is bool flag)
            {
                buf.Add((byte)'C');
                buf.Add(flag ? (byte)1 : (byte)0);
            }
            else if (prop is string s)
            {
                buf.Add((byte)'S');
                byte[] data = Encoding.UTF8.GetBytes(s);
                buf.AddRange(BitConverter.GetBytes((uint)data.Length));
                buf.AddRange(data);
            }
            else if (prop is PropArray arr)
            {
                buf.Add((byte)arr.Type);
                buf.AddRange(BitConverter.GetBytes(arr.Count));
                buf.AddRange(BitConverter.GetBytes(arr.Zlib ? 1u : 0u));
                if (arr.Zlib)
                {
                    byte[] compressed = ZlibCompress(arr.RawLe);
                    buf.AddRange(BitConverter.GetBytes((uint)compressed.Length));
                    buf.AddRange(compressed);
                }
                else
                {
                    buf.AddRange(BitConverter.GetBytes((uint)arr.RawLe.Length));
                    buf.AddRange(arr.RawLe);
                }
            }
            else
            {
                throw new InvalidOperationException("Unsupported synthetic FBX property type: " + (prop == null ? "null" : prop.GetType().Name));
            }
        }

        /// <summary>zlib stream: 0x78 0x9C header + raw DEFLATE + Adler32 (big-endian).</summary>
        public static byte[] ZlibCompress(byte[] raw)
        {
            byte[] deflateBody;
            using (var ms = new MemoryStream())
            {
                using (var deflate = new DeflateStream(ms, CompressionLevel.Optimal, leaveOpen: true))
                {
                    deflate.Write(raw, 0, raw.Length);
                }
                deflateBody = ms.ToArray();
            }

            uint adler = Adler32(raw);
            var result = new byte[2 + deflateBody.Length + 4];
            result[0] = 0x78;
            result[1] = 0x9C;
            Array.Copy(deflateBody, 0, result, 2, deflateBody.Length);
            result[result.Length - 4] = (byte)((adler >> 24) & 0xFF);
            result[result.Length - 3] = (byte)((adler >> 16) & 0xFF);
            result[result.Length - 2] = (byte)((adler >> 8) & 0xFF);
            result[result.Length - 1] = (byte)(adler & 0xFF);
            return result;
        }

        public static uint Adler32(byte[] data)
        {
            const uint MOD = 65521;
            uint a = 1, b = 0;
            for (int i = 0; i < data.Length; i++)
            {
                a = (a + data[i]) % MOD;
                b = (b + a) % MOD;
            }
            return (b << 16) | a;
        }
    }

    #endregion

    /// <summary>
    /// Issue 23 tests. EditMode-safe: importer/archive paths run on the editor
    /// synchronization context (accepted by both importers since the Issue 23
    /// context fix) and every Unity object is destroyed after each test.
    /// </summary>
    public class AvatarIssue23FbxArchiveTests
    {
        #region FbxBinaryParser

        [Test]
        public void FbxParser_V7500_ParsesDocumentStructure()
        {
            byte[] data = SyntheticFbx.BuildQuadFbx(7500);
            var result = FbxBinaryParser.Parse(data);

            Assert.IsTrue(result.Success, $"Parse failed: {result.Error}");
            Assert.IsFalse(result.IsAscii);
            Assert.IsNotNull(result.Document);
            Assert.AreEqual(7500u, result.Document.Version);
            Assert.IsNotNull(result.Document.FindRoot("Objects"));
            Assert.IsNotNull(result.Document.FindRoot("Connections"));
            Assert.IsNotNull(result.Document.FindRoot("GlobalSettings"));
            Assert.Greater(result.Document.NodeCount, 0);
        }

        [Test]
        public void FbxParser_V7400_32BitLayout_ParsesDocument()
        {
            byte[] data = SyntheticFbx.BuildQuadFbx(7400);
            var result = FbxBinaryParser.Parse(data);

            Assert.IsTrue(result.Success, $"Parse failed: {result.Error}");
            Assert.AreEqual(7400u, result.Document.Version);

            var objects = result.Document.FindRoot("Objects");
            Assert.IsNotNull(objects);
            var geometry = objects.FindChild("Geometry");
            Assert.IsNotNull(geometry);
            Assert.AreEqual(200L, FbxBinaryParser.AsLong(geometry.Properties[0], 0));
        }

        [Test]
        public void FbxParser_VerticesRawArray_MatchesValues()
        {
            byte[] data = SyntheticFbx.BuildQuadFbx(7500);
            var result = FbxBinaryParser.Parse(data);
            Assert.IsTrue(result.Success, result.Error);

            var geometry = result.Document.FindRoot("Objects").FindChild("Geometry");
            var verticesNode = geometry.FindChild("Vertices");
            Assert.IsNotNull(verticesNode);
            Assert.AreEqual(1, verticesNode.Properties.Count);
            Assert.AreEqual('d', verticesNode.Properties[0].Type);

            float[] values = FbxBinaryParser.AsFloatArray(verticesNode.Properties[0]);
            Assert.AreEqual(12, values.Length);
            // (0,0,0) (1,0,0) (1,1,0) (0,1,0)
            float[] expected = { 0f, 0f, 0f, 1f, 0f, 0f, 1f, 1f, 0f, 0f, 1f, 0f };
            for (int i = 0; i < values.Length; i++)
                Assert.AreEqual(expected[i], values[i], 1e-4f, $"Vertex value {i} mismatch");
        }

        [Test]
        public void FbxParser_PolygonVertexIndexZlibArray_DecodesExactly()
        {
            byte[] data = SyntheticFbx.BuildQuadFbx(7500);
            var result = FbxBinaryParser.Parse(data);
            Assert.IsTrue(result.Success, result.Error);

            var geometry = result.Document.FindRoot("Objects").FindChild("Geometry");
            var pviNode = geometry.FindChild("PolygonVertexIndex");
            Assert.IsNotNull(pviNode);
            Assert.AreEqual('i', pviNode.Properties[0].Type);

            int[] values = FbxBinaryParser.AsIntArray(pviNode.Properties[0]);
            Assert.AreEqual(4, values.Length);
            // Last index of the polygon encoded as -(v+1) = -4.
            CollectionAssert.AreEqual(new[] { 0, 1, 2, -4 }, values);
        }

        [Test]
        public void FbxParser_ScalarAndStringProperties_AreTyped()
        {
            byte[] data = SyntheticFbx.BuildQuadFbx(7500);
            var result = FbxBinaryParser.Parse(data);
            Assert.IsTrue(result.Success, result.Error);

            var headerVersion = result.Document.FindRoot("FBXHeaderExtension").FindChild("FBXHeaderVersion");
            Assert.AreEqual('I', headerVersion.Properties[0].Type);
            Assert.AreEqual(1003, headerVersion.Properties[0].Int32);

            var creator = result.Document.FindRoot("FBXHeaderExtension").FindChild("Creator");
            Assert.AreEqual('S', creator.Properties[0].Type);
            Assert.AreEqual("AvatarIssue23Tests", creator.Properties[0].Str);

            var unitScale = result.Document.FindRoot("GlobalSettings").FindChild("UnitScaleFactor");
            Assert.AreEqual('D', unitScale.Properties[0].Type);
            Assert.AreEqual(1.0, FbxBinaryParser.AsDouble(unitScale.Properties[0], -1.0), 1e-6);
        }

        [Test]
        public void FbxParser_Connections_ParsesCRecords()
        {
            byte[] data = SyntheticFbx.BuildQuadFbx(7500);
            var result = FbxBinaryParser.Parse(data);
            Assert.IsTrue(result.Success, result.Error);

            var connections = result.Document.FindRoot("Connections");
            var cRecords = connections.Children.Where(c => c.Name == "C").ToList();
            Assert.AreEqual(2, cRecords.Count);

            // Model -> scene root
            Assert.AreEqual("OO", FbxBinaryParser.AsString(cRecords[0].Properties[0]));
            Assert.AreEqual(100L, FbxBinaryParser.AsLong(cRecords[0].Properties[1], -1));
            Assert.AreEqual(0L, FbxBinaryParser.AsLong(cRecords[0].Properties[2], -1));
            // Geometry -> Model
            Assert.AreEqual(200L, FbxBinaryParser.AsLong(cRecords[1].Properties[1], -1));
            Assert.AreEqual(100L, FbxBinaryParser.AsLong(cRecords[1].Properties[2], -1));
        }

        [Test]
        public void FbxParser_BadMagic_ReportsNotBinaryFbx()
        {
            byte[] data = SyntheticFbx.BuildQuadFbx(7500);
            data[0] = (byte)'X';
            var result = FbxBinaryParser.Parse(data);

            Assert.IsFalse(result.Success);
            StringAssert.Contains("Not a binary FBX", result.Error);
        }

        [Test]
        public void FbxParser_UnsupportedVersion_IsRejected()
        {
            byte[] data = SyntheticFbx.BuildQuadFbx(7500);
            byte[] versionBytes = BitConverter.GetBytes(9999u);
            Array.Copy(versionBytes, 0, data, 23, 4);
            var result = FbxBinaryParser.Parse(data);

            Assert.IsFalse(result.Success);
            StringAssert.Contains("Unsupported FBX version", result.Error);
        }

        [Test]
        public void FbxParser_TruncatedData_ReportsError()
        {
            byte[] data = SyntheticFbx.BuildQuadFbx(7500);
            byte[] truncated = new byte[40]; // header + start of first record only
            Array.Copy(data, truncated, truncated.Length);
            var result = FbxBinaryParser.Parse(truncated);

            Assert.IsFalse(result.Success);
            Assert.IsNotEmpty(result.Error);
        }

        [Test]
        public void FbxParser_TooSmallInput_IsRejected()
        {
            var result = FbxBinaryParser.Parse(new byte[10]);
            Assert.IsFalse(result.Success);
            StringAssert.Contains("too small", result.Error);
        }

        [Test]
        public void FbxParser_AsciiHeader_IsFlaggedNotBinary()
        {
            // Must exceed the 27-byte binary header length for the ASCII detection path.
            byte[] data = Encoding.ASCII.GetBytes("; FBX 7.4.0 project file\r\n; AvatarIssue23 test fixture");
            var result = FbxBinaryParser.Parse(data);

            Assert.IsFalse(result.Success);
            Assert.IsTrue(result.IsAscii, "ASCII FBX should be flagged");
            StringAssert.Contains("Not a binary FBX", result.Error);
        }

        #endregion

        #region FbxImporter (end-to-end, EditMode safe)

        [UnityTest]
        public IEnumerator FbxImporter_QuadGeometry_ImportsMesh()
        {
            byte[] data = SyntheticFbx.BuildQuadFbx(7500);
            var task = FbxImporter.ImportFromBytesAsync(data, null, "issue23_quad", CancellationToken.None);
            yield return new WaitUntil(() => task.IsCompleted);

            Assert.IsFalse(task.IsFaulted, $"Import threw: {task.Exception}");
            var result = task.Result;
            Assert.IsTrue(result.Success, $"FBX import failed: {result.Error}");
            Assert.IsNotNull(result.RootObject);
            Assert.AreEqual(1, result.Meshes.Count, "Quad should produce exactly one mesh");
            Assert.AreEqual(4, result.Meshes[0].vertexCount, "Quad should produce 4 expanded corners");
            Assert.AreEqual(6, result.Meshes[0].triangles.Length, "Quad fan-triangulates into 2 triangles");
            Assert.IsFalse(result.Skinned, "A quad has no skin and must not be reported as skinned");
            Assert.AreEqual(0, result.BoneCount, "A quad has no bones");
            Assert.AreEqual(0, result.TextureAssigned, "An untextured quad binds no textures");

            // Hierarchy: root -> model GameObject with MeshFilter + MeshRenderer.
            var filters = result.RootObject.GetComponentsInChildren<MeshFilter>(true);
            Assert.GreaterOrEqual(filters.Length, 1, "Model mesh filter missing");

            UnityEngine.Object.DestroyImmediate(result.RootObject);
        }

        [UnityTest]
        public IEnumerator FbxImporter_FuzzyTextureResolution_BindsRenamedArchiveTextures()
        {
            // Mirrors product 1430: the FBX references 10003_w_Myriam_*_8k.jpg while
            // the archive ships 10016_w_Myriam_*_2k/8k.jpg. Exact basename matching used
            // to leave both slots unbound (0 texture(s) imported, material untextured).
            string root = Path.Combine(Path.GetTempPath(), "avatar_fbx_fuzzy_" + Guid.NewGuid().ToString("N"));
            string texDir = Path.Combine(root, "tex");
            Directory.CreateDirectory(texDir);

            GameObject importedRoot = null;
            try
            {
                // 1x1 PNG; the importer only needs a decodable image.
                byte[] png = Convert.FromBase64String(
                    "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");
                File.WriteAllBytes(Path.Combine(texDir, "10016_w_Myriam_Body_D_2k.png"), png);
                File.WriteAllBytes(Path.Combine(texDir, "10016_w_Myriam_Body_D_8k.png"), png);
                File.WriteAllBytes(Path.Combine(texDir, "10016_w_Myriam_Body_N_2k.png"), png);
                File.WriteAllBytes(Path.Combine(texDir, "10016_w_Myriam_Body_N_8k.png"), png);

                byte[] data = SyntheticFbx.BuildTexturedQuadFbx(
                    7500,
                    @"..\10003_w_Myriam\tex\10003_w_Myriam_Body_D_8k.jpg",
                    @"C:\__SHARE\_Modelos Scans 3D\10003_w_Myriam\tex\10003_w_Myriam_Body_D_8k.jpg",
                    @"..\10003_w_Myriam\tex\10003_w_Myriam_Body_N_8k.jpg",
                    @"C:\__SHARE\_Modelos Scans 3D\10003_w_Myriam\tex\10003_w_Myriam_Body_N_8k.jpg");

                var task = FbxImporter.ImportFromBytesAsync(data, root, "issue23_fuzzy_texture", CancellationToken.None);
                yield return new WaitUntil(() => task.IsCompleted);

                Assert.IsFalse(task.IsFaulted, $"Import threw: {task.Exception}");
                var result = task.Result;
                importedRoot = result.RootObject;

                Assert.IsTrue(result.Success, $"FBX import failed: {result.Error}");
                Assert.AreEqual(2, result.Textures.Count,
                    "Diffuse and normal references must both resolve to renamed archive files");

                var names = result.Textures.Select(t => t.name).ToArray();
                CollectionAssert.AreEquivalent(
                    new[] { "10016_w_Myriam_Body_D_2k", "10016_w_Myriam_Body_N_2k" }, names,
                    "2k variants must win over 8k to keep WebGL texture memory sane");

                var renderer = result.RootObject.GetComponentInChildren<MeshRenderer>(true);
                Assert.IsNotNull(renderer, "Imported model has no MeshRenderer");
                Material material = renderer.sharedMaterial;
                Assert.IsNotNull(material, "Imported model has no material");

                Texture diffuse = material.HasProperty("_BaseMap")
                    ? material.GetTexture("_BaseMap")
                    : material.GetTexture("_MainTex");
                Assert.IsNotNull(diffuse, "Diffuse texture was not bound to the material");
                Assert.AreEqual("10016_w_Myriam_Body_D_2k", diffuse.name);

                Texture normal = material.GetTexture("_BumpMap");
                Assert.IsNotNull(normal, "Normal texture was not bound to the material");
                Assert.AreEqual("10016_w_Myriam_Body_N_2k", normal.name);
                Assert.IsTrue(material.IsKeywordEnabled("_NORMALMAP"),
                    "URP Lit needs the _NORMALMAP keyword for the normal map to take effect");
                Assert.AreEqual(2, result.TextureAssigned,
                    "Both the diffuse and the normal slot must be counted as assigned");
                Assert.IsFalse(result.Skinned, "The synthetic quad has no skin");
            }
            finally
            {
                if (importedRoot != null) UnityEngine.Object.DestroyImmediate(importedRoot);
                if (Directory.Exists(root)) Directory.Delete(root, true);
            }
        }

        [UnityTest]
        public IEnumerator FbxImporter_CorruptData_FailsGracefullyWithoutObjects()
        {
            var random = new System.Random(12345);
            var garbage = new byte[512];
            random.NextBytes(garbage);
            // Keep the FBX magic so the file passes the header check but breaks later.
            byte[] fbx = SyntheticFbx.BuildQuadFbx(7500);
            Array.Copy(fbx, 0, garbage, 0, 27);

            var task = FbxImporter.ImportFromBytesAsync(garbage, null, "issue23_corrupt", CancellationToken.None);
            yield return new WaitUntil(() => task.IsCompleted);

            Assert.IsFalse(task.IsFaulted, "Corrupt data should fail gracefully, not throw");
            var result = task.Result;
            Assert.IsFalse(result.Success, "Corrupt data must not import successfully");
            Assert.IsNotEmpty(result.Error);
            Assert.IsNull(result.RootObject, "Failed import must not leave a root object behind");
        }

        [UnityTest]
        public IEnumerator FbxImporter_AsciiFbx_IsRejectedWithClearError()
        {
            byte[] ascii = Encoding.ASCII.GetBytes("; FBX 7.4.0 project file\r\nmore ascii");
            var task = FbxImporter.ImportFromBytesAsync(ascii, null, "issue23_ascii", CancellationToken.None);
            yield return new WaitUntil(() => task.IsCompleted);

            Assert.IsFalse(task.IsFaulted);
            var result = task.Result;
            Assert.IsFalse(result.Success);
            StringAssert.Contains("ASCII", result.Error);
        }

        #endregion

        #region AvatarArchiveService

        static string CreateTempZipPath()
            => Path.Combine(Path.GetTempPath(), "avatar_issue23_" + Guid.NewGuid().ToString("N") + ".zip");

        static void BuildTestZip(string zipPath, params Tuple<string, byte[]>[] entries)
        {
            using (var fs = new FileStream(zipPath, FileMode.Create, FileAccess.Write))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                foreach (var entry in entries)
                {
                    ZipArchiveEntry zipEntry = zip.CreateEntry(entry.Item1, CompressionLevel.NoCompression);
                    using (Stream stream = zipEntry.Open())
                        stream.Write(entry.Item2, 0, entry.Item2.Length);
                }
            }
        }

        [UnityTest]
        public IEnumerator ArchiveExtract_ClassifiesFbxAndTextures()
        {
            string zipPath = CreateTempZipPath();
            try
            {
                BuildTestZip(zipPath,
                    new Tuple<string, byte[]>("model.fbx", SyntheticFbx.BuildQuadFbx(7500)),
                    new Tuple<string, byte[]>("textures/diffuse.jpg", new byte[] { 1, 2, 3, 4 }),
                    new Tuple<string, byte[]>("readme.txt", Encoding.UTF8.GetBytes("hello")));

                var task = AvatarArchiveService.ExtractAsync(zipPath, "issue23_product", CancellationToken.None);
                yield return new WaitUntil(() => task.IsCompleted);

                Assert.IsFalse(task.IsFaulted, $"Extract threw: {task.Exception}");
                var inspection = task.Result;
                Assert.IsTrue(inspection.Success, $"Extract failed: {inspection.Error}");
                Assert.AreEqual(1, inspection.FbxCount);
                Assert.AreEqual(1, inspection.TextureCount);
                Assert.AreEqual(0, inspection.GlbCount);
                StringAssert.EndsWith("model.fbx", inspection.FbxPath);
                Assert.AreEqual(3, inspection.ExtractedFiles.Count);
                Assert.IsTrue(Directory.Exists(inspection.ExtractDir));

                AvatarArchiveService.CleanUp(inspection);
                Assert.IsFalse(Directory.Exists(inspection.ExtractDir), "CleanUp must delete the extract dir");
            }
            finally
            {
                if (File.Exists(zipPath)) TestFileCleanup.DeleteFile(zipPath);
            }
        }

        [UnityTest]
        public IEnumerator ArchiveExtract_SmallestFbxWins()
        {
            string zipPath = CreateTempZipPath();
            try
            {
                byte[] big = SyntheticFbx.BuildQuadFbx(7500)
                    .Concat(new byte[2048]).ToArray(); // larger file
                byte[] small = SyntheticFbx.BuildQuadFbx(7500);

                BuildTestZip(zipPath,
                    new Tuple<string, byte[]>("big.fbx", big),
                    new Tuple<string, byte[]>("small.fbx", small));

                var task = AvatarArchiveService.ExtractAsync(zipPath, "issue23_two_fbx", CancellationToken.None);
                yield return new WaitUntil(() => task.IsCompleted);

                var inspection = task.Result;
                Assert.IsTrue(inspection.Success, inspection.Error);
                Assert.AreEqual(2, inspection.FbxCount);
                StringAssert.EndsWith("small.fbx", inspection.FbxPath, "The smallest FBX must win");

                AvatarArchiveService.CleanUp(inspection);
            }
            finally
            {
                if (File.Exists(zipPath)) TestFileCleanup.DeleteFile(zipPath);
            }
        }

        [UnityTest]
        public IEnumerator ArchiveExtract_UnsafeEntryNames_AreSkipped()
        {
            string zipPath = CreateTempZipPath();
            try
            {
                BuildTestZip(zipPath,
                    new Tuple<string, byte[]>("../evil.txt", Encoding.UTF8.GetBytes("evil")),
                    new Tuple<string, byte[]>("a/../../evil2.txt", Encoding.UTF8.GetBytes("evil")),
                    new Tuple<string, byte[]>("C:/abs.txt", Encoding.UTF8.GetBytes("evil")),
                    new Tuple<string, byte[]>("/abs2.txt", Encoding.UTF8.GetBytes("evil")),
                    new Tuple<string, byte[]>("model.fbx", SyntheticFbx.BuildQuadFbx(7500)));

                var task = AvatarArchiveService.ExtractAsync(zipPath, "issue23_traversal", CancellationToken.None);
                yield return new WaitUntil(() => task.IsCompleted);

                Assert.IsFalse(task.IsFaulted, $"Extract threw: {task.Exception}");
                var inspection = task.Result;
                Assert.IsTrue(inspection.Success, $"Extract failed: {inspection.Error}");
                Assert.AreEqual(1, inspection.ExtractedFiles.Count, "Only the safe FBX entry must be extracted");
                StringAssert.EndsWith("model.fbx", inspection.ExtractedFiles[0]);

                AvatarArchiveService.CleanUp(inspection);
            }
            finally
            {
                if (File.Exists(zipPath)) TestFileCleanup.DeleteFile(zipPath);
            }
        }

        [UnityTest]
        public IEnumerator ArchiveExtract_NoImportableModel_ReportsError()
        {
            string zipPath = CreateTempZipPath();
            try
            {
                BuildTestZip(zipPath,
                    new Tuple<string, byte[]>("readme.txt", Encoding.UTF8.GetBytes("no model here")));

                var task = AvatarArchiveService.ExtractAsync(zipPath, "issue23_empty", CancellationToken.None);
                yield return new WaitUntil(() => task.IsCompleted);

                var inspection = task.Result;
                Assert.IsFalse(task.IsFaulted, task.Exception?.Message);
                Assert.IsFalse(inspection.Success);
                StringAssert.Contains("no importable model", inspection.Error);
            }
            finally
            {
                if (File.Exists(zipPath)) TestFileCleanup.DeleteFile(zipPath);
            }
        }

        [UnityTest]
        public IEnumerator ArchiveExtract_GltfOnly_ReportsExternalResources()
        {
            string zipPath = CreateTempZipPath();
            try
            {
                BuildTestZip(zipPath,
                    new Tuple<string, byte[]>("scene.gltf", Encoding.UTF8.GetBytes("{}")));

                var task = AvatarArchiveService.ExtractAsync(zipPath, "issue23_gltf", CancellationToken.None);
                yield return new WaitUntil(() => task.IsCompleted);

                var inspection = task.Result;
                Assert.IsFalse(task.IsFaulted, task.Exception?.Message);
                Assert.IsFalse(inspection.Success);
                StringAssert.Contains(".gltf", inspection.Error);
            }
            finally
            {
                if (File.Exists(zipPath)) TestFileCleanup.DeleteFile(zipPath);
            }
        }

        [UnityTest]
        public IEnumerator ArchiveExtract_CorruptZip_ReportsError()
        {
            string zipPath = CreateTempZipPath();
            try
            {
                byte[] garbage = new byte[256];
                new System.Random(7).NextBytes(garbage);
                File.WriteAllBytes(zipPath, garbage);

                var task = AvatarArchiveService.ExtractAsync(zipPath, "issue23_corruptzip", CancellationToken.None);
                yield return new WaitUntil(() => task.IsCompleted);

                var inspection = task.Result;
                Assert.IsFalse(task.IsFaulted, task.Exception?.Message);
                Assert.IsFalse(inspection.Success);
                StringAssert.Contains("not a valid ZIP", inspection.Error);
            }
            finally
            {
                if (File.Exists(zipPath)) TestFileCleanup.DeleteFile(zipPath);
            }
        }

        [UnityTest]
        public IEnumerator ArchiveExtract_MissingFile_ReportsError()
        {
            string zipPath = CreateTempZipPath(); // never created
            var task = AvatarArchiveService.ExtractAsync(zipPath, "issue23_missing", CancellationToken.None);
            yield return new WaitUntil(() => task.IsCompleted);

            Assert.IsFalse(task.IsFaulted, task.Exception?.Message);
            var inspection = task.Result;
            Assert.IsFalse(inspection.Success);
            StringAssert.Contains("not found", inspection.Error);
        }

        #endregion

        #region RealtimeMovementPayloadJson wire format

        // Exact dedicated-server broadcast shape (SERVER_Issue23_Avatar.md).
        const string FlatServerJson = "{"
            + "\"roomId\":\"room_abc\","
            + "\"userId\":\"usr_123\","
            + "\"playerId\":\"plr_456\","
            + "\"userName\":\"player1\","
            + "\"connectionId\":\"conn_789\","
            + "\"serverId\":\"srv_01\","
            + "\"sessionId\":\"sess_xyz\","
            + "\"sequence\":42,"
            + "\"clientTimestampUnixMs\":1730000000000,"
            + "\"serverTimestampUnixMs\":1730000001000,"
            + "\"px\":1.5,\"py\":0.0,\"pz\":-3.2,"
            + "\"rx\":0,\"ry\":0,\"rz\":0,\"rw\":1,"
            + "\"vx\":0,\"vy\":0,\"vz\":0,"
            + "\"avatarCode\":\"2\","
            + "\"avatarRev\":\"v1\""
            + "}";

        [Test]
        public void PayloadTryParse_FlatServerFormat_ParsesAllFields()
        {
            Assert.IsTrue(RealtimeMovementPayloadJson.TryParse(FlatServerJson, out var snapshot),
                "The dedicated-server flat format must parse");

            Assert.AreEqual("room_abc", snapshot.roomId);
            Assert.AreEqual("plr_456", snapshot.playerId);
            Assert.AreEqual(42L, snapshot.sequence);
            Assert.AreEqual(1730000000000L, snapshot.sentAtMs);
            Assert.AreEqual(1.5f, snapshot.position.x, 1e-4f);
            Assert.AreEqual(0f, snapshot.position.y, 1e-4f);
            Assert.AreEqual(-3.2f, snapshot.position.z, 1e-4f);
            Assert.AreEqual(0f, snapshot.rotation.x, 1e-5f);
            Assert.AreEqual(0f, snapshot.rotation.y, 1e-5f);
            Assert.AreEqual(0f, snapshot.rotation.z, 1e-5f);
            Assert.AreEqual(1f, snapshot.rotation.w, 1e-5f);
            Assert.AreEqual(0f, snapshot.velocity.x, 1e-4f);
            Assert.IsTrue(snapshot.IsValid());
        }

        [Test]
        public void PayloadTryParse_FlatAvatarCode_MapsToAvatarId()
        {
            Assert.IsTrue(RealtimeMovementPayloadJson.TryParse(FlatServerJson, out var snapshot));
            Assert.AreEqual("2", snapshot.avatarId, "avatarCode must be accepted as the avatar id");
            Assert.AreEqual("v1", snapshot.avatarRev);
        }

        [Test]
        public void PayloadTryParse_AvatarIdPreferred_WhenBothFieldsPresent()
        {
            string json = "{\"playerId\":\"p1\",\"avatarId\":\"1422\",\"avatarCode\":\"2\"}";
            Assert.IsTrue(RealtimeMovementPayloadJson.TryParse(json, out var snapshot));
            Assert.AreEqual("1422", snapshot.avatarId);
        }

        [Test]
        public void PayloadTryParse_AvatarCodeUsed_WhenAvatarIdAbsent()
        {
            string json = "{\"playerId\":\"p1\",\"avatarCode\":\"7\",\"avatarRev\":\"r\"}";
            Assert.IsTrue(RealtimeMovementPayloadJson.TryParse(json, out var snapshot));
            Assert.AreEqual("7", snapshot.avatarId);
            Assert.AreEqual("r", snapshot.avatarRev);
        }

        [Test]
        public void PayloadTryParse_ClientTimestamp_IsSentAtFallback()
        {
            string json = "{\"playerId\":\"p1\",\"clientTimestampUnixMs\":1234567890}";
            Assert.IsTrue(RealtimeMovementPayloadJson.TryParse(json, out var snapshot));
            Assert.AreEqual(1234567890L, snapshot.sentAtMs);
        }

        [Test]
        public void PayloadTryParse_FlatOverridesNested_WhenFlatPresent()
        {
            string json = "{\"playerId\":\"p1\",\"px\":5,\"py\":6,\"pz\":7,"
                + "\"position\":{\"x\":1,\"y\":2,\"z\":3}}";
            Assert.IsTrue(RealtimeMovementPayloadJson.TryParse(json, out var snapshot));
            Assert.AreEqual(5f, snapshot.position.x, 1e-4f);
            Assert.AreEqual(6f, snapshot.position.y, 1e-4f);
            Assert.AreEqual(7f, snapshot.position.z, 1e-4f);
        }

        [Test]
        public void PayloadTryParse_NestedPosition_Works()
        {
            string json = "{\"playerId\":\"p1\",\"position\":{\"x\":1,\"y\":2,\"z\":3}}";
            Assert.IsTrue(RealtimeMovementPayloadJson.TryParse(json, out var snapshot));
            Assert.AreEqual(1f, snapshot.position.x, 1e-4f);
            Assert.AreEqual(2f, snapshot.position.y, 1e-4f);
            Assert.AreEqual(3f, snapshot.position.z, 1e-4f);
        }

        [Test]
        public void PayloadBuild_TryParse_RoundTrip()
        {
            var position = new Vector3(1.5f, 2.25f, -3.75f);
            var rotation = new Quaternion(0.1f, 0.2f, 0.3f, 0.9f);
            var velocity = new Vector3(0f, 5f, 0f);

            string json = RealtimeMovementPayloadJson.Build("room-1", "plr-1", position, rotation, velocity, 7, "1422", "rev-9");
            Assert.IsNotEmpty(json);

            Assert.IsTrue(RealtimeMovementPayloadJson.TryParse(json, out var snapshot), "Round-trip parse failed");
            Assert.AreEqual("room-1", snapshot.roomId);
            Assert.AreEqual("plr-1", snapshot.playerId);
            Assert.AreEqual(7L, snapshot.sequence);
            Assert.AreEqual("1422", snapshot.avatarId);
            Assert.AreEqual("rev-9", snapshot.avatarRev);
            Assert.AreEqual(position.x, snapshot.position.x, 1e-4f);
            Assert.AreEqual(position.y, snapshot.position.y, 1e-4f);
            Assert.AreEqual(position.z, snapshot.position.z, 1e-4f);
            Assert.AreEqual(rotation.x, snapshot.rotation.x, 1e-4f);
            Assert.AreEqual(rotation.y, snapshot.rotation.y, 1e-4f);
            Assert.AreEqual(rotation.z, snapshot.rotation.z, 1e-4f);
            Assert.AreEqual(rotation.w, snapshot.rotation.w, 1e-4f);
            Assert.AreEqual(velocity.x, snapshot.velocity.x, 1e-4f);
            Assert.AreEqual(velocity.y, snapshot.velocity.y, 1e-4f);
            Assert.AreEqual(velocity.z, snapshot.velocity.z, 1e-4f);
            Assert.Greater(snapshot.sentAtMs, 0L, "Build must include sentAtMs");
        }

        [Test]
        public void PayloadTryParse_MissingPlayerId_IsInvalid()
        {
            string json = "{\"px\":1,\"py\":2,\"pz\":3}";
            Assert.IsFalse(RealtimeMovementPayloadJson.TryParse(json, out _));
        }

        [Test]
        public void PayloadTryParse_EmptyAndGarbage_AreInvalidNotThrowing()
        {
            Assert.IsFalse(RealtimeMovementPayloadJson.TryParse(null, out _));
            Assert.IsFalse(RealtimeMovementPayloadJson.TryParse(string.Empty, out _));
            Assert.IsFalse(RealtimeMovementPayloadJson.TryParse("   ", out _));
            Assert.IsFalse(RealtimeMovementPayloadJson.TryParse("not json at all", out _));
            Assert.IsFalse(RealtimeMovementPayloadJson.TryParse("{", out _));
        }

        #endregion
    }
}
