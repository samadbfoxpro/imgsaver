using System;
using System.Collections.Generic;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace imgsaver
{
    /// <summary>
    /// Self-contained, zero-dependency ISO/IEC 18004 QR Code generator (Byte mode, Versions 1..14).
    /// </summary>
    public static class QrCodeGenerator
    {
        private static readonly int[] GfExp = new int[512];
        private static readonly int[] GfLog = new int[256];

        static QrCodeGenerator()
        {
            int x = 1;
            for (int i = 0; i < 255; i++)
            {
                GfExp[i] = x;
                GfLog[x] = i;
                x <<= 1;
                if ((x & 0x100) != 0)
                    x ^= 0x11D;
            }
            for (int i = 255; i < 512; i++)
                GfExp[i] = GfExp[i - 255];
        }

        private readonly record struct VersionSpec(
            int Version,
            int TotalCodewords,
            int EccPerBlock,
            int Group1Blocks,
            int Group1DataCodewords,
            int Group2Blocks,
            int Group2DataCodewords,
            int[] AlignmentCenters);

        // ECC Level M specifications for Versions 1..14
        private static readonly VersionSpec[] VersionsM =
        {
            new(1,  26,  10, 1, 16, 0, 0,  Array.Empty<int>()),
            new(2,  44,  16, 1, 28, 0, 0,  new[] { 6, 18 }),
            new(3,  70,  26, 1, 44, 0, 0,  new[] { 6, 22 }),
            new(4,  100, 18, 2, 32, 0, 0,  new[] { 6, 26 }),
            new(5,  134, 24, 2, 43, 0, 0,  new[] { 6, 30 }),
            new(6,  172, 16, 4, 27, 0, 0,  new[] { 6, 34 }),
            new(7,  196, 18, 4, 31, 0, 0,  new[] { 6, 22, 38 }),
            new(8,  242, 22, 2, 38, 2, 39, new[] { 6, 24, 42 }),
            new(9,  292, 22, 3, 36, 2, 37, new[] { 6, 26, 46 }),
            new(10, 346, 26, 4, 43, 1, 44, new[] { 6, 28, 50 }),
            new(11, 404, 30, 1, 50, 4, 51, new[] { 6, 30, 54 }),
            new(12, 466, 22, 6, 36, 2, 37, new[] { 6, 32, 58 }),
            new(13, 532, 22, 8, 37, 1, 38, new[] { 6, 34, 62 }),
            new(14, 581, 24, 4, 40, 5, 41, new[] { 6, 26, 46, 66 }),
        };

        public static BitmapSource GenerateBitmap(string text, int targetPixels = 260)
        {
            bool[,] modules = GenerateMatrix(text ?? string.Empty);
            int size = modules.GetLength(0);
            const int quietZone = 4;
            int totalModules = size + quietZone * 2;
            int scale = Math.Max(2, targetPixels / totalModules);
            int imgSize = totalModules * scale;

            var wb = new WriteableBitmap(imgSize, imgSize, 96, 96, PixelFormats.Bgra32, null);
            byte[] pixels = new byte[imgSize * imgSize * 4];

            for (int y = 0; y < imgSize; y++)
            {
                int my = y / scale - quietZone;
                for (int x = 0; x < imgSize; x++)
                {
                    int mx = x / scale - quietZone;
                    bool isDark = mx >= 0 && mx < size && my >= 0 && my < size && modules[my, mx];
                    byte c = isDark ? (byte)15 : (byte)255;
                    int idx = (y * imgSize + x) * 4;
                    pixels[idx + 0] = c;
                    pixels[idx + 1] = c;
                    pixels[idx + 2] = c;
                    pixels[idx + 3] = 255;
                }
            }

            wb.WritePixels(new Int32Rect(0, 0, imgSize, imgSize), pixels, imgSize * 4, 0);
            wb.Freeze();
            return wb;
        }

        public static bool[,] GenerateMatrix(string text)
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(text);
            VersionSpec spec = SelectVersion(utf8.Length);

            int totalDataCodewords = spec.Group1Blocks * spec.Group1DataCodewords +
                                     spec.Group2Blocks * spec.Group2DataCodewords;

            // Encode in Byte Mode (0100)
            var bits = new List<int>(totalDataCodewords * 8);
            AppendBits(bits, 0b0100, 4);
            int countBitLen = spec.Version <= 9 ? 8 : 16;
            int headerBytes = spec.Version <= 9 ? 2 : 3;
            int maxBytes = Math.Min(utf8.Length, totalDataCodewords - headerBytes);
            AppendBits(bits, maxBytes, countBitLen);
            for (int i = 0; i < maxBytes; i++)
                AppendBits(bits, utf8[i], 8);

            // Terminator + byte-align + pad codewords
            int maxBits = totalDataCodewords * 8;
            int termLen = Math.Min(4, maxBits - bits.Count);
            AppendBits(bits, 0, termLen);
            while (bits.Count % 8 != 0)
                bits.Add(0);

            int padByteIndex = 0;
            while (bits.Count < maxBits)
            {
                AppendBits(bits, (padByteIndex++ % 2 == 0) ? 0xEC : 0x11, 8);
            }

            byte[] dataCodewords = new byte[totalDataCodewords];
            for (int i = 0; i < totalDataCodewords; i++)
            {
                int b = 0;
                for (int bit = 0; bit < 8; bit++)
                    b = (b << 1) | bits[i * 8 + bit];
                dataCodewords[i] = (byte)b;
            }

            byte[] finalCodewords = InterleaveBlocks(dataCodewords, spec);

            int size = spec.Version * 4 + 17;
            var matrix = new bool[size, size];
            var isFunction = new bool[size, size];

            DrawFunctionPatterns(matrix, isFunction, spec);
            PlaceDataBits(matrix, isFunction, finalCodewords);

            int bestMask = 0;
            int bestPenalty = int.MaxValue;
            for (int mask = 0; mask < 8; mask++)
            {
                ApplyMask(matrix, isFunction, mask);
                WriteFormatInfo(matrix, mask);
                int penalty = CalculatePenalty(matrix);
                if (penalty < bestPenalty)
                {
                    bestPenalty = penalty;
                    bestMask = mask;
                }
                ApplyMask(matrix, isFunction, mask); // undo
            }

            ApplyMask(matrix, isFunction, bestMask);
            WriteFormatInfo(matrix, bestMask);
            if (spec.Version >= 7)
                WriteVersionInfo(matrix, spec.Version);

            return matrix;
        }

        private static VersionSpec SelectVersion(int byteLength)
        {
            foreach (var v in VersionsM)
            {
                int totalData = v.Group1Blocks * v.Group1DataCodewords + v.Group2Blocks * v.Group2DataCodewords;
                int headerBytes = v.Version <= 9 ? 2 : 3;
                if (byteLength + headerBytes <= totalData)
                    return v;
            }
            return VersionsM[^1];
        }

        private static void AppendBits(List<int> bits, int val, int count)
        {
            for (int i = count - 1; i >= 0; i--)
                bits.Add((val >> i) & 1);
        }

        private static byte[] InterleaveBlocks(byte[] data, VersionSpec spec)
        {
            int totalBlocks = spec.Group1Blocks + spec.Group2Blocks;
            var dataBlocks = new byte[totalBlocks][];
            var eccBlocks = new byte[totalBlocks][];
            byte[] genPoly = ComputeReedSolomonDivisor(spec.EccPerBlock);

            int offset = 0;
            for (int i = 0; i < totalBlocks; i++)
            {
                int len = i < spec.Group1Blocks ? spec.Group1DataCodewords : spec.Group2DataCodewords;
                dataBlocks[i] = new byte[len];
                Array.Copy(data, offset, dataBlocks[i], 0, len);
                offset += len;
                eccBlocks[i] = ComputeReedSolomonRemainder(dataBlocks[i], genPoly);
            }

            var result = new List<byte>(spec.TotalCodewords);
            int maxDataLen = Math.Max(spec.Group1DataCodewords, spec.Group2DataCodewords);
            for (int col = 0; col < maxDataLen; col++)
            {
                for (int b = 0; b < totalBlocks; b++)
                {
                    if (col < dataBlocks[b].Length)
                        result.Add(dataBlocks[b][col]);
                }
            }
            for (int col = 0; col < spec.EccPerBlock; col++)
            {
                for (int b = 0; b < totalBlocks; b++)
                    result.Add(eccBlocks[b][col]);
            }

            return result.ToArray();
        }

        private static byte[] ComputeReedSolomonDivisor(int degree)
        {
            byte[] result = new byte[degree];
            result[degree - 1] = 1;
            int root = 1;
            for (int i = 0; i < degree; i++)
            {
                for (int j = 0; j < degree; j++)
                {
                    result[j] = GfMultiply(result[j], (byte)root);
                    if (j + 1 < degree)
                        result[j] ^= result[j + 1];
                }
                root = GfMultiply((byte)root, 0x02);
            }
            return result;
        }

        private static byte[] ComputeReedSolomonRemainder(byte[] data, byte[] divisor)
        {
            byte[] result = new byte[divisor.Length];
            foreach (byte b in data)
            {
                byte factor = (byte)(b ^ result[0]);
                Array.Copy(result, 1, result, 0, result.Length - 1);
                result[^1] = 0;
                for (int i = 0; i < divisor.Length; i++)
                    result[i] ^= GfMultiply(divisor[i], factor);
            }
            return result;
        }

        private static byte GfMultiply(byte a, byte b)
        {
            if (a == 0 || b == 0) return 0;
            return (byte)GfExp[GfLog[a] + GfLog[b]];
        }

        private static void DrawFunctionPatterns(bool[,] matrix, bool[,] isFunction, VersionSpec spec)
        {
            int size = matrix.GetLength(0);

            // Finder patterns + separators
            DrawFinderPattern(matrix, isFunction, 0, 0);
            DrawFinderPattern(matrix, isFunction, size - 7, 0);
            DrawFinderPattern(matrix, isFunction, 0, size - 7);

            // Timing patterns
            for (int i = 8; i < size - 8; i++)
            {
                bool dark = (i % 2 == 0);
                SetFunctionModule(matrix, isFunction, 6, i, dark);
                SetFunctionModule(matrix, isFunction, i, 6, dark);
            }

            // Alignment patterns
            int[] centers = spec.AlignmentCenters;
            for (int i = 0; i < centers.Length; i++)
            {
                for (int j = 0; j < centers.Length; j++)
                {
                    bool isFinderCorner = (i == 0 && j == 0) ||
                                          (i == 0 && j == centers.Length - 1) ||
                                          (i == centers.Length - 1 && j == 0);
                    if (!isFinderCorner)
                        DrawAlignmentPattern(matrix, isFunction, centers[i], centers[j]);
                }
            }

            // Dark module
            SetFunctionModule(matrix, isFunction, 8, 4 * spec.Version + 9, true);

            // Reserve format info areas
            for (int i = 0; i < 9; i++)
            {
                if (i != 6)
                {
                    SetFunctionModule(matrix, isFunction, 8, i, false);
                    SetFunctionModule(matrix, isFunction, i, 8, false);
                }
            }
            for (int i = size - 8; i < size; i++)
            {
                SetFunctionModule(matrix, isFunction, 8, i, false);
                SetFunctionModule(matrix, isFunction, i, 8, false);
            }

            // Reserve version info areas for v >= 7
            if (spec.Version >= 7)
            {
                for (int i = 0; i < 6; i++)
                {
                    for (int j = 0; j < 3; j++)
                    {
                        SetFunctionModule(matrix, isFunction, i, size - 11 + j, false);
                        SetFunctionModule(matrix, isFunction, size - 11 + j, i, false);
                    }
                }
            }
        }

        private static void DrawFinderPattern(bool[,] matrix, bool[,] isFunction, int x0, int y0)
        {
            int size = matrix.GetLength(0);
            for (int dy = -1; dy <= 7; dy++)
            {
                for (int dx = -1; dx <= 7; dx++)
                {
                    int x = x0 + dx;
                    int y = y0 + dy;
                    if (x < 0 || x >= size || y < 0 || y >= size) continue;

                    bool dark = dx >= 0 && dx <= 6 && dy >= 0 && dy <= 6 &&
                                (dx == 0 || dx == 6 || dy == 0 || dy == 6 ||
                                 (dx >= 2 && dx <= 4 && dy >= 2 && dy <= 4));
                    SetFunctionModule(matrix, isFunction, x, y, dark);
                }
            }
        }

        private static void DrawAlignmentPattern(bool[,] matrix, bool[,] isFunction, int cx, int cy)
        {
            for (int dy = -2; dy <= 2; dy++)
            {
                for (int dx = -2; dx <= 2; dx++)
                {
                    int dist = Math.Max(Math.Abs(dx), Math.Abs(dy));
                    SetFunctionModule(matrix, isFunction, cx + dx, cy + dy, dist != 1);
                }
            }
        }

        private static void SetFunctionModule(bool[,] matrix, bool[,] isFunction, int x, int y, bool dark)
        {
            matrix[y, x] = dark;
            isFunction[y, x] = true;
        }

        private static void PlaceDataBits(bool[,] matrix, bool[,] isFunction, byte[] data)
        {
            int size = matrix.GetLength(0);
            int bitIndex = 0;
            int totalBits = data.Length * 8;

            for (int right = size - 1; right >= 1; right -= 2)
            {
                if (right == 6) right = 5; // skip vertical timing column
                for (int vert = 0; vert < size; vert++)
                {
                    for (int j = 0; j < 2; j++)
                    {
                        int x = right - j;
                        bool upward = ((right + 1) & 2) == 0;
                        int y = upward ? size - 1 - vert : vert;
                        if (!isFunction[y, x] && bitIndex < totalBits)
                        {
                            bool bit = ((data[bitIndex >> 3] >> (7 - (bitIndex & 7))) & 1) != 0;
                            matrix[y, x] = bit;
                            bitIndex++;
                        }
                    }
                }
            }
        }

        private static void ApplyMask(bool[,] matrix, bool[,] isFunction, int mask)
        {
            int size = matrix.GetLength(0);
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    if (isFunction[y, x]) continue;
                    bool invert = mask switch
                    {
                        0 => (x + y) % 2 == 0,
                        1 => y % 2 == 0,
                        2 => x % 3 == 0,
                        3 => (x + y) % 3 == 0,
                        4 => (x / 3 + y / 2) % 2 == 0,
                        5 => x * y % 2 + x * y % 3 == 0,
                        6 => (x * y % 2 + x * y % 3) % 2 == 0,
                        7 => ((x + y) % 2 + x * y % 3) % 2 == 0,
                        _ => false
                    };
                    if (invert)
                        matrix[y, x] = !matrix[y, x];
                }
            }
        }

        private static void WriteFormatInfo(bool[,] matrix, int mask)
        {
            int size = matrix.GetLength(0);
            // ECC Level M indicator = 00
            int data = (0b00 << 3) | mask;
            int rem = data;
            for (int i = 0; i < 10; i++)
                rem = (rem << 1) ^ (((rem >> 9) & 1) * 0x537);
            int bits = ((data << 10) | rem) ^ 0x5412;

            // Matrix is indexed as matrix[y, x] (row, col)
            for (int i = 0; i <= 5; i++)
                matrix[i, 8] = ((bits >> i) & 1) != 0;
            matrix[7, 8] = ((bits >> 6) & 1) != 0;
            matrix[8, 8] = ((bits >> 7) & 1) != 0;
            matrix[8, 7] = ((bits >> 8) & 1) != 0;
            for (int i = 9; i < 15; i++)
                matrix[8, 14 - i] = ((bits >> i) & 1) != 0;

            for (int i = 0; i < 8; i++)
                matrix[8, size - 1 - i] = ((bits >> i) & 1) != 0;
            for (int i = 8; i < 15; i++)
                matrix[size - 15 + i, 8] = ((bits >> i) & 1) != 0;
        }

        private static void WriteVersionInfo(bool[,] matrix, int version)
        {
            int size = matrix.GetLength(0);
            int rem = version;
            for (int i = 0; i < 12; i++)
                rem = (rem << 1) ^ (((rem >> 11) & 1) * 0x1F25);
            int bits = (version << 12) | rem;

            for (int i = 0; i < 18; i++)
            {
                bool dark = ((bits >> i) & 1) != 0;
                int a = size - 11 + i % 3;
                int b = i / 3;
                matrix[a, b] = dark;
                matrix[b, a] = dark;
            }
        }

        private static int CalculatePenalty(bool[,] matrix)
        {
            int size = matrix.GetLength(0);
            int penalty = 0;

            // Rule 1: adjacent modules in row/col
            for (int y = 0; y < size; y++)
            {
                int runX = 1, runY = 1;
                for (int x = 1; x < size; x++)
                {
                    if (matrix[y, x] == matrix[y, x - 1]) { runX++; if (runX == 5) penalty += 3; else if (runX > 5) penalty++; }
                    else runX = 1;

                    if (matrix[x, y] == matrix[x - 1, y]) { runY++; if (runY == 5) penalty += 3; else if (runY > 5) penalty++; }
                    else runY = 1;
                }
            }

            // Rule 2: 2x2 blocks
            for (int y = 0; y < size - 1; y++)
            {
                for (int x = 0; x < size - 1; x++)
                {
                    bool c = matrix[y, x];
                    if (matrix[y, x + 1] == c && matrix[y + 1, x] == c && matrix[y + 1, x + 1] == c)
                        penalty += 3;
                }
            }

            return penalty;
        }
    }
}
