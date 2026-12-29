using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace Network_A.Avatar
{
    /// <summary>
    /// Binary FBX container parser (pure C#, no UnityEngine dependencies).
    ///
    /// Verified against real Meta3D product files (FBX 7500, 3ds Max/Blender exports):
    ///   Header: "Kaydara FBX Binary  " (20 bytes) + 0x00 0x1A 0x00 + uint32 version.
    ///   Record (v>=7500): u64 endOffset, u64 numProperties, u64 propertyListLen, u8 nameLen,
    ///                     name, properties, optional nested records (ended by a 13-byte
    ///                     null sentinel or endOffset). v<7500 uses u32 fields.
    ///   Property types: Y(i16) C(bool) I(i32) F(f32) D(f64) L(i64) S(string) R(binary)
    ///                   and arrays f/d/l/i/b: u32 count, u32 encoding (0=raw, 1=zlib),
    ///                   u32 compressedLength, data.
    ///   Connection 'C' records: [S "OO"|"OP", L childId, L parentId, S label?].
    ///
    /// Safety: node/depth/element caps; zlib stream length bounds; no Unity types so it can
    /// be exercised by standalone tests against real files.
    /// </summary>
    public static class FbxBinaryParser
    {
        const int MaxDepth = 64;
        const long MaxNodes = 500_000;
        const long MaxArrayElements = 100_000_000;
        const long MaxFileLength = 256 * 1024 * 1024;

        public class FbxValue
        {
            public char Type;                 // Y C I F D L S R f d l i b
            public short Int16;
            public int Int32;
            public long Int64;
            public float Float32;
            public double Float64;
            public bool Bool;
            public string Str;                // S
            public byte[] Bytes;              // R
            public Array Array;               // f=float[], d=double[], l=long[], i=int[], b=bool[]
        }

        public class FbxNode
        {
            public string Name;
            public List<FbxValue> Properties = new List<FbxValue>();
            public List<FbxNode> Children = new List<FbxNode>();

            public FbxNode FindChild(string name)
            {
                for (int i = 0; i < Children.Count; i++)
                {
                    if (string.Equals(Children[i].Name, name, StringComparison.Ordinal)) return Children[i];
                }
                return null;
            }

            public int FindChildCount(string name)
            {
                int c = 0;
                for (int i = 0; i < Children.Count; i++)
                {
                    if (string.Equals(Children[i].Name, name, StringComparison.Ordinal)) c++;
                }
                return c;
            }
        }

        public class FbxDocument
        {
            public uint Version;
            public List<FbxNode> Roots = new List<FbxNode>();
            public long NodeCount;

            public FbxNode FindRoot(string name)
            {
                for (int i = 0; i < Roots.Count; i++)
                {
                    if (string.Equals(Roots[i].Name, name, StringComparison.Ordinal)) return Roots[i];
                }
                return null;
            }
        }

        public class FbxParseResult
        {
            public bool Success;
            public string Error;
            public FbxDocument Document;
            public bool IsAscii;
        }

        // ------------------------------------------------------------------ public API

        public static FbxParseResult Parse(byte[] data)
        {
            var result = new FbxParseResult();
            if (data == null || data.Length < 27)
            {
                result.Error = "Data too small for FBX header.";
                return result;
            }
            if (data.Length > MaxFileLength)
            {
                result.Error = $"FBX file size ({data.Length} bytes) exceeds the maximum allowed ({MaxFileLength} bytes).";
                return result;
            }

            // Header check.
            const string magic = "Kaydara FBX Binary  ";
            for (int i = 0; i < 20; i++)
            {
                if (data[i] != (byte)magic[i])
                {
                    result.Error = "Not a binary FBX file (missing Kaydara FBX Binary header).";
                    if (LooksLikeAsciiFbx(data)) result.IsAscii = true;
                    return result;
                }
            }
            if (data[20] != 0x00 || data[21] != 0x1A || data[22] != 0x00)
            {
                result.Error = "Not a binary FBX file (invalid header sentinel).";
                return result;
            }

            uint version = BitConverter.ToUInt32(data, 23);
            if (version < 6100 || version > 9900)
            {
                result.Error = $"Unsupported FBX version {version}.";
                return result;
            }

            var document = new FbxDocument { Version = version };
            int offset = 27;

            while (offset < data.Length)
            {
                // Trailing null sentinel record (13 zero bytes) or clean EOF.
                if (offset + 13 <= data.Length && IsNullRecord(data, offset))
                    break;

                FbxNode node;
                int nextOffset;
                string error = ReadNode(data, offset, data.Length, version, document, 0, out node, out nextOffset);
                if (error != null)
                {
                    result.Error = $"FBX parse error at offset {offset}: {error}";
                    return result;
                }
                if (node != null) document.Roots.Add(node);
                if (nextOffset <= offset)
                {
                    result.Error = $"FBX parse error: record at offset {offset} made no progress.";
                    return result;
                }
                offset = nextOffset;
                if (document.NodeCount > MaxNodes)
                {
                    result.Error = $"FBX node count exceeded the maximum allowed ({MaxNodes}).";
                    return result;
                }
            }

            result.Success = true;
            result.Document = document;
            return result;
        }

        static bool LooksLikeAsciiFbx(byte[] data)
        {
            // ASCII FBX files start with a comment like "; FBX 7.4.0 project file".
            if (data.Length < 8) return false;
            return data[0] == (byte)';';
        }

        static bool IsNullRecord(byte[] data, int offset)
        {
            for (int i = 0; i < 13; i++)
            {
                if (data[offset + i] != 0) return false;
            }
            return true;
        }

        // ------------------------------------------------------------------ node reading

        /// <summary>Reads one node record; returns error or null. nextOffset = record end.</summary>
        static string ReadNode(
            byte[] data, int offset, int dataEnd, uint version, FbxDocument document, int depth,
            out FbxNode node, out int nextOffset)
        {
            node = null;
            nextOffset = offset;

            if (depth > MaxDepth) return $"nesting deeper than {MaxDepth}.";
            document.NodeCount++;
            if (document.NodeCount > MaxNodes) return $"node count exceeded {MaxNodes}.";

            bool is64 = version >= 7500;
            int o = offset;

            long endOffset;
            long propertyCount;
            long propertyListLength;
            if (is64)
            {
                if (o + 24 > dataEnd) return "truncated record header.";
                endOffset = (long)BitConverter.ToUInt64(data, o); o += 8;
                propertyCount = (long)BitConverter.ToUInt64(data, o); o += 8;
                propertyListLength = (long)BitConverter.ToUInt64(data, o); o += 8;
            }
            else
            {
                if (o + 12 > dataEnd) return "truncated record header.";
                endOffset = BitConverter.ToUInt32(data, o); o += 4;
                propertyCount = BitConverter.ToUInt32(data, o); o += 4;
                propertyListLength = BitConverter.ToUInt32(data, o); o += 4;
            }

            if (o >= dataEnd) return "truncated record name.";
            int nameLength = data[o]; o++;
            if (nameLength < 0 || o + nameLength > dataEnd) return "truncated record name.";
            string name = Encoding.ASCII.GetString(data, o, nameLength); o += nameLength;

            var n = new FbxNode { Name = name };
            node = n;

            // Sanity: endOffset must stay within the buffer. Some writers emit 0 for
            // the last record; guard against non-monotonic offsets.
            if (endOffset < o || endOffset > dataEnd)
                return $"endOffset {endOffset} is out of bounds.";

            // Properties.
            int propertiesStart = o;
            int propertiesEnd = propertiesStart + (int)propertyListLength;
            if (propertiesEnd > endOffset) return "property list length exceeds record end.";
            for (long i = 0; i < propertyCount; i++)
            {
                if (o >= propertiesEnd) return "property list ran out before property count.";
                string perror = ReadProperty(data, ref o, propertiesEnd, out FbxValue value);
                if (perror != null) return perror;
                n.Properties.Add(value);
            }
            o = propertiesEnd; // advance to the declared end of the property list
            if (o > endOffset) return "properties overflow record end.";

            // Nested records: present when there is room for at least one more record
            // header plus (for v>=7400) the 13-byte null sentinel.
            int sentinel = version >= 7400 ? 13 : 0;
            int nestedEnd = (int)endOffset - sentinel;
            while (o < nestedEnd)
            {
                if (version >= 7400 && IsNullRecord(data, o)) break;
                if (IsNullRecord(data, o)) break; // tolerate sentinel-less early stop
                string cerror = ReadNode(data, o, nestedEnd, version, document, depth + 1, out FbxNode child, out int childNext);
                if (cerror != null) return cerror;
                if (child != null) n.Children.Add(child);
                if (childNext <= o) return "nested record made no progress.";
                o = childNext;
            }

            nextOffset = (int)endOffset;
            return null;
        }

        static string ReadProperty(byte[] data, ref int o, int end, out FbxValue value)
        {
            value = null;
            if (o >= end) return "property header out of bounds.";
            char type = (char)data[o]; o++;

            var v = new FbxValue { Type = type };
            value = v;

            switch (type)
            {
                case 'Y':
                    if (o + 2 > end) return "truncated Y property.";
                    v.Int16 = BitConverter.ToInt16(data, o); o += 2;
                    return null;

                case 'C':
                    if (o + 1 > end) return "truncated C property.";
                    v.Bool = data[o] != 0; o += 1;
                    return null;

                case 'I':
                    if (o + 4 > end) return "truncated I property.";
                    v.Int32 = BitConverter.ToInt32(data, o); o += 4;
                    return null;

                case 'F':
                    if (o + 4 > end) return "truncated F property.";
                    v.Float32 = BitConverter.ToSingle(data, o); o += 4;
                    return null;

                case 'D':
                    if (o + 8 > end) return "truncated D property.";
                    v.Float64 = BitConverter.ToDouble(data, o); o += 8;
                    return null;

                case 'L':
                    if (o + 8 > end) return "truncated L property.";
                    v.Int64 = BitConverter.ToInt64(data, o); o += 8;
                    return null;

                case 'S':
                case 'R':
                {
                    if (o + 4 > end) return "truncated string/binary property.";
                    uint length = BitConverter.ToUInt32(data, o); o += 4;
                    if (length > (uint)(end - o)) return "string/binary length exceeds bounds.";
                    byte[] bytes = new byte[length];
                    Array.Copy(data, o, bytes, 0, (int)length); o += (int)length;
                    v.Bytes = bytes;
                    if (type == 'S') v.Str = Encoding.UTF8.GetString(bytes);
                    return null;
                }

                case 'f':
                case 'd':
                case 'l':
                case 'i':
                case 'b':
                {
                    if (o + 12 > end) return "truncated array header.";
                    uint arrayLength = BitConverter.ToUInt32(data, o); o += 4;
                    uint encoding = BitConverter.ToUInt32(data, o); o += 4;
                    uint compressedLength = BitConverter.ToUInt32(data, o); o += 4;

                    int elementSize = type == 'f' ? 4 : type == 'd' ? 8 : type == 'l' ? 8 : type == 'i' ? 4 : 1;
                    if (arrayLength > (long)MaxArrayElements) return $"array length {arrayLength} exceeds the cap.";
                    if (o + (long)compressedLength > end) return "array data exceeds bounds.";

                    byte[] raw;
                    if (encoding == 0)
                    {
                        if (compressedLength != arrayLength * (uint)elementSize)
                            return "raw array length mismatch.";
                        raw = new byte[compressedLength];
                        Array.Copy(data, o, raw, 0, (int)compressedLength);
                    }
                    else if (encoding == 1)
                    {
                        string zerror = InflateZlib(data, o, (int)compressedLength, arrayLength * (uint)elementSize, out raw);
                        if (zerror != null) return zerror;
                    }
                    else
                    {
                        return $"unknown array encoding {encoding}.";
                    }
                    o += (int)compressedLength;

                    switch (type)
                    {
                        case 'f':
                        {
                            var arr = new float[arrayLength];
                            for (int k = 0; k < (int)arrayLength; k++)
                                arr[k] = BitConverter.ToSingle(raw, k * 4);
                            v.Array = arr;
                            break;
                        }
                        case 'd':
                        {
                            var arr = new double[arrayLength];
                            for (int k = 0; k < (int)arrayLength; k++)
                                arr[k] = BitConverter.ToDouble(raw, k * 8);
                            v.Array = arr;
                            break;
                        }
                        case 'l':
                        {
                            var arr = new long[arrayLength];
                            for (int k = 0; k < (int)arrayLength; k++)
                                arr[k] = BitConverter.ToInt64(raw, k * 8);
                            v.Array = arr;
                            break;
                        }
                        case 'i':
                        {
                            var arr = new int[arrayLength];
                            for (int k = 0; k < (int)arrayLength; k++)
                                arr[k] = BitConverter.ToInt32(raw, k * 4);
                            v.Array = arr;
                            break;
                        }
                        case 'b':
                        {
                            var arr = new bool[arrayLength];
                            for (int k = 0; k < (int)arrayLength; k++)
                                arr[k] = raw[k] != 0;
                            v.Array = arr;
                            break;
                        }
                    }
                    return null;
                }

                default:
                    return $"unknown property type '{type}'.";
            }
        }

        /// <summary>
        /// FBX arrays use zlib format (2-byte zlib header + raw DEFLATE + 4-byte Adler32).
        /// .NET's DeflateStream expects the raw DEFLATE body, so skip the 2-byte header.
        /// </summary>
        static string InflateZlib(byte[] data, int offset, int compressedLength, long expectedBytes, out byte[] output)
        {
            output = null;
            if (compressedLength <= 2) return "compressed array too small.";
            long cap = expectedBytes + 64; // small slack for rounding; arrays must match declared size
            var source = new MemoryStream(data, offset + 2, compressedLength - 2, writable: false);
            try
            {
                using (var deflate = new DeflateStream(source, CompressionMode.Decompress, leaveOpen: true))
                using (var target = new MemoryStream())
                {
                    byte[] buffer = new byte[65536];
                    long total = 0;
                    while (true)
                    {
                        int read = deflate.Read(buffer, 0, buffer.Length);
                        if (read <= 0) break;
                        total += read;
                        if (total > cap) return "inflated array exceeds declared size.";
                        target.Write(buffer, 0, read);
                    }
                    byte[] result = target.ToArray();
                    if (result.Length != expectedBytes)
                        return $"inflated array size {result.Length} != declared {expectedBytes}.";
                    output = result;
                    return null;
                }
            }
            catch (Exception ex)
            {
                // Retry without skipping the zlib header in case the stream is raw DEFLATE.
                try
                {
                    var source2 = new MemoryStream(data, offset, compressedLength, writable: false);
                    using (var deflate = new DeflateStream(source2, CompressionMode.Decompress, leaveOpen: true))
                    using (var target = new MemoryStream())
                    {
                        byte[] buffer = new byte[65536];
                        long total = 0;
                        while (true)
                        {
                            int read = deflate.Read(buffer, 0, buffer.Length);
                            if (read <= 0) break;
                            total += read;
                            if (total > cap) return "inflated array exceeds declared size.";
                            target.Write(buffer, 0, read);
                        }
                        byte[] result = target.ToArray();
                        if (result.Length != expectedBytes)
                            return $"inflated array size {result.Length} != declared {expectedBytes}.";
                        output = result;
                        return null;
                    }
                }
                catch
                {
                    return "zlib inflate failed: " + ex.Message;
                }
            }
        }

        // ------------------------------------------------------------------ value helpers

        public static double AsDouble(FbxValue v, double fallback)
        {
            if (v == null) return fallback;
            switch (v.Type)
            {
                case 'D': return v.Float64;
                case 'F': return v.Float32;
                case 'I': return v.Int32;
                case 'L': return v.Int64;
                case 'Y': return v.Int16;
                case 'C': return v.Bool ? 1.0 : 0.0;
                default: return fallback;
            }
        }

        public static long AsLong(FbxValue v, long fallback)
        {
            if (v == null) return fallback;
            switch (v.Type)
            {
                case 'L': return v.Int64;
                case 'I': return v.Int32;
                case 'Y': return v.Int16;
                case 'D': return (long)v.Float64;
                case 'F': return (long)v.Float32;
                case 'C': return v.Bool ? 1 : 0;
                default: return fallback;
            }
        }

        public static string AsString(FbxValue v)
        {
            return v != null && v.Type == 'S' ? v.Str : null;
        }

        public static float[] AsFloatArray(FbxValue v)
        {
            if (v == null || v.Array == null) return null;
            var d = v.Array as double[];
            if (d != null)
            {
                var arr = new float[d.Length];
                for (int i = 0; i < d.Length; i++) arr[i] = (float)d[i];
                return arr;
            }
            var f = v.Array as float[];
            if (f != null) return f;
            return null;
        }

        public static int[] AsIntArray(FbxValue v)
        {
            if (v == null || v.Array == null) return null;
            return v.Array as int[];
        }
    }
}
