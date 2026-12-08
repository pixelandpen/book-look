using System.Globalization;
using System.Text;

namespace BookLook.Infrastructure.Security;

/// <summary>
/// Pure-C# ISO/IEC 18004 Byte-mode QR Code generator (ECC Level M, Versions 1..10, up to 213 UTF-8 bytes)
/// emitting crisp inline SVG markup so MFA TOTP secrets are rendered locally without contacting any third-party QR service.
/// </summary>
public static class QrCodeSvgGenerator
{
    private readonly record struct VersionSpec(
        int Version,
        int TotalCodewords,
        int EccPerBlock,
        int Group1Blocks,
        int Group1DataCodewords,
        int Group2Blocks,
        int Group2DataCodewords,
        int[] AlignmentCenters);

    // ISO/IEC 18004 Table 9 (Error Correction Level M) for Versions 1..10
    private static readonly VersionSpec[] Specs =
    [
        new(1, 26, 10, 1, 16, 0, 0, []),
        new(2, 44, 16, 1, 28, 0, 0, [6, 18]),
        new(3, 70, 26, 1, 44, 0, 0, [6, 22]),
        new(4, 100, 18, 2, 32, 0, 0, [6, 26]),
        new(5, 134, 24, 2, 43, 0, 0, [6, 30]),
        new(6, 172, 16, 4, 27, 0, 0, [6, 34]),
        new(7, 196, 18, 4, 31, 0, 0, [6, 22, 38]),
        new(8, 242, 22, 2, 38, 2, 39, [6, 24, 42]),
        new(9, 292, 22, 3, 36, 2, 37, [6, 26, 46]),
        new(10, 346, 26, 4, 43, 1, 44, [6, 28, 50])
    ];

    public static bool[,] EncodeMatrix(string text)
    {
        ArgumentException.ThrowIfNullOrEmpty(text);

        var payload = Encoding.UTF8.GetBytes(text);
        var spec = SelectVersion(payload.Length);
        var dataCodewords = EncodeByteModeData(payload, spec);
        var finalCodewords = BuildErrorCorrectedStream(dataCodewords, spec);

        var size = 17 + (4 * spec.Version);
        var isFunction = new bool[size, size];
        var baseModules = new bool[size, size];

        DrawFunctionPatterns(baseModules, isFunction, spec);
        DrawCodewords(baseModules, isFunction, finalCodewords);

        // Evaluate all 8 ISO/IEC 18004 masks and pick the lowest penalty score
        var bestPenalty = int.MaxValue;
        bool[,]? bestMatrix = null;

        for (var mask = 0; mask < 8; mask++)
        {
            var candidate = (bool[,])baseModules.Clone();
            ApplyMask(candidate, isFunction, mask);
            DrawFormatBits(candidate, mask);
            if (spec.Version >= 7)
            {
                DrawVersionBits(candidate, spec.Version);
            }

            var penalty = ComputePenaltyScore(candidate);
            if (penalty < bestPenalty)
            {
                bestPenalty = penalty;
                bestMatrix = candidate;
            }
        }

        return bestMatrix!;
    }

    public static string GenerateSvg(string text, int quietZoneModules = 4)
    {
        var matrix = EncodeMatrix(text);
        var size = matrix.GetLength(0);
        var total = size + (quietZoneModules * 2);

        var sb = new StringBuilder(size * size * 8);
        sb.Append(CultureInfo.InvariantCulture, $"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 {total} {total}\" role=\"img\" aria-label=\"Authenticator QR code\" shape-rendering=\"crispEdges\">");
        sb.Append(CultureInfo.InvariantCulture, $"<rect width=\"{total}\" height=\"{total}\" fill=\"#FFFFFF\"/>");
        sb.Append("<path fill=\"#111827\" d=\"");

        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                if (matrix[y, x])
                {
                    sb.Append(CultureInfo.InvariantCulture, $"M{x + quietZoneModules},{y + quietZoneModules}h1v1h-1z");
                }
            }
        }

        sb.Append("\"/></svg>");
        return sb.ToString();
    }

    private static VersionSpec SelectVersion(int byteCount)
    {
        foreach (var spec in Specs)
        {
            var totalDataBytes = (spec.Group1Blocks * spec.Group1DataCodewords) + (spec.Group2Blocks * spec.Group2DataCodewords);
            var headerBits = spec.Version <= 9 ? 12 : 20; // 4-bit mode + 8/16-bit char count
            var capacityBytes = ((totalDataBytes * 8) - headerBits) / 8;
            if (byteCount <= capacityBytes)
            {
                return spec;
            }
        }

        throw new ArgumentException($"QR payload length ({byteCount} bytes) exceeds maximum supported capacity (213 bytes).", nameof(byteCount));
    }

    private static byte[] EncodeByteModeData(byte[] payload, VersionSpec spec)
    {
        var totalDataBytes = (spec.Group1Blocks * spec.Group1DataCodewords) + (spec.Group2Blocks * spec.Group2DataCodewords);
        var totalDataBits = totalDataBytes * 8;
        List<bool> bits = [with(capacity: totalDataBits)];

        // Mode indicator: Byte mode = 0100
        AppendBits(bits, 0b0100, 4);

        // Character count indicator (8 bits for V1..V9, 16 bits for V10+)
        var countBits = spec.Version <= 9 ? 8 : 16;
        AppendBits(bits, payload.Length, countBits);

        foreach (var b in payload)
        {
            AppendBits(bits, b, 8);
        }

        // Terminator (up to 4 zero bits)
        var terminatorLen = Math.Min(4, totalDataBits - bits.Count);
        AppendBits(bits, 0, terminatorLen);

        // Pad to byte boundary
        while (bits.Count % 8 != 0)
        {
            bits.Add(false);
        }

        var result = new byte[totalDataBytes];
        var byteIndex = 0;
        for (var i = 0; i < bits.Count; i += 8)
        {
            byte val = 0;
            for (var j = 0; j < 8; j++)
            {
                val = (byte)((val << 1) | (bits[i + j] ? 1 : 0));
            }

            result[byteIndex++] = val;
        }

        // Pad codewords alternating 0xEC, 0x11
        byte[] padBytes = [0xEC, 0x11];
        var padIdx = 0;
        while (byteIndex < totalDataBytes)
        {
            result[byteIndex++] = padBytes[padIdx];
            padIdx ^= 1;
        }

        return result;
    }

    private static byte[] BuildErrorCorrectedStream(byte[] dataCodewords, VersionSpec spec)
    {
        var generator = ComputeReedSolomonGenerator(spec.EccPerBlock);
        var totalBlocks = spec.Group1Blocks + spec.Group2Blocks;
        var dataBlocks = new byte[totalBlocks][];
        var eccBlocks = new byte[totalBlocks][];

        var offset = 0;
        for (var b = 0; b < totalBlocks; b++)
        {
            var blockLen = b < spec.Group1Blocks ? spec.Group1DataCodewords : spec.Group2DataCodewords;
            var block = new byte[blockLen];
            Buffer.BlockCopy(dataCodewords, offset, block, 0, blockLen);
            offset += blockLen;

            dataBlocks[b] = block;
            eccBlocks[b] = ComputeReedSolomonRemainder(block, generator);
        }

        var stream = new byte[spec.TotalCodewords];
        var outPos = 0;
        var maxDataLen = Math.Max(spec.Group1DataCodewords, spec.Group2DataCodewords);

        for (var i = 0; i < maxDataLen; i++)
        {
            for (var b = 0; b < totalBlocks; b++)
            {
                if (i < dataBlocks[b].Length)
                {
                    stream[outPos++] = dataBlocks[b][i];
                }
            }
        }

        for (var i = 0; i < spec.EccPerBlock; i++)
        {
            for (var b = 0; b < totalBlocks; b++)
            {
                stream[outPos++] = eccBlocks[b][i];
            }
        }

        return stream;
    }

    private static byte[] ComputeReedSolomonGenerator(int degree)
    {
        var result = new byte[degree];
        result[degree - 1] = 1;

        byte root = 1;
        for (var i = 0; i < degree; i++)
        {
            for (var j = 0; j < degree; j++)
            {
                result[j] = GfMultiply(result[j], root);
                if (j + 1 < degree)
                {
                    result[j] ^= result[j + 1];
                }
            }

            root = GfMultiply(root, 0x02);
        }

        return result;
    }

    private static byte[] ComputeReedSolomonRemainder(byte[] data, byte[] generator)
    {
        var remainder = new byte[generator.Length];
        foreach (var b in data)
        {
            var factor = (byte)(b ^ remainder[0]);
            Buffer.BlockCopy(remainder, 1, remainder, 0, remainder.Length - 1);
            remainder[^1] = 0;

            for (var i = 0; i < generator.Length; i++)
            {
                remainder[i] ^= GfMultiply(generator[i], factor);
            }
        }

        return remainder;
    }

    private static byte GfMultiply(byte x, byte y)
    {
        var z = 0;
        for (var i = 7; i >= 0; i--)
        {
            z = (z << 1) ^ ((z >> 7) * 0x11D);
            z ^= ((y >> i) & 1) * x;
        }

        return (byte)z;
    }

    private static void DrawFunctionPatterns(bool[,] modules, bool[,] isFunction, VersionSpec spec)
    {
        var size = modules.GetLength(0);

        // Timing patterns
        for (var i = 0; i < size; i++)
        {
            SetFunctionModule(modules, isFunction, 6, i, i % 2 == 0);
            SetFunctionModule(modules, isFunction, i, 6, i % 2 == 0);
        }

        // Three finder patterns + white separators
        DrawFinderPattern(modules, isFunction, 3, 3);
        DrawFinderPattern(modules, isFunction, size - 4, 3);
        DrawFinderPattern(modules, isFunction, 3, size - 4);

        // Alignment patterns
        var centers = spec.AlignmentCenters;
        for (var i = 0; i < centers.Length; i++)
        {
            for (var j = 0; j < centers.Length; j++)
            {
                var isTopLeft = i == 0 && j == 0;
                var isTopRight = i == 0 && j == centers.Length - 1;
                var isBottomLeft = i == centers.Length - 1 && j == 0;
                if (isTopLeft || isTopRight || isBottomLeft)
                {
                    continue;
                }

                DrawAlignmentPattern(modules, isFunction, centers[i], centers[j]);
            }
        }

        // Reserve format information areas (filled per mask later)
        DrawFormatBits(modules, 0, isFunction);

        // Reserve version information areas for V7+
        if (spec.Version >= 7)
        {
            DrawVersionBits(modules, spec.Version, isFunction);
        }
    }

    private static void DrawFinderPattern(bool[,] modules, bool[,] isFunction, int centerX, int centerY)
    {
        var size = modules.GetLength(0);
        for (var dy = -4; dy <= 4; dy++)
        {
            for (var dx = -4; dx <= 4; dx++)
            {
                var x = centerX + dx;
                var y = centerY + dy;
                if (x < 0 || x >= size || y < 0 || y >= size)
                {
                    continue;
                }

                var dist = Math.Max(Math.Abs(dx), Math.Abs(dy));
                var dark = dist != 2 && dist != 4;
                SetFunctionModule(modules, isFunction, x, y, dark);
            }
        }
    }

    private static void DrawAlignmentPattern(bool[,] modules, bool[,] isFunction, int centerX, int centerY)
    {
        for (var dy = -2; dy <= 2; dy++)
        {
            for (var dx = -2; dx <= 2; dx++)
            {
                var dist = Math.Max(Math.Abs(dx), Math.Abs(dy));
                SetFunctionModule(modules, isFunction, centerX + dx, centerY + dy, dist != 1);
            }
        }
    }

    private static void DrawFormatBits(bool[,] modules, int mask, bool[,]? isFunction = null)
    {
        var size = modules.GetLength(0);
        // ECC Level M = 00
        var data = (0b00 << 3) | mask;
        var rem = data;
        for (var i = 0; i < 10; i++)
        {
            rem = (rem << 1) ^ ((rem >> 9) * 0x537);
        }

        var bits = ((data << 10) | rem) ^ 0x5412;

        // First copy around top-left finder
        for (var i = 0; i <= 5; i++)
        {
            SetFormatModule(modules, isFunction, 8, i, GetBit(bits, i));
        }

        SetFormatModule(modules, isFunction, 8, 7, GetBit(bits, 6));
        SetFormatModule(modules, isFunction, 8, 8, GetBit(bits, 7));
        SetFormatModule(modules, isFunction, 7, 8, GetBit(bits, 8));

        for (var i = 9; i < 15; i++)
        {
            SetFormatModule(modules, isFunction, 14 - i, 8, GetBit(bits, i));
        }

        // Second copy along bottom-left & top-right
        for (var i = 0; i < 8; i++)
        {
            SetFormatModule(modules, isFunction, size - 1 - i, 8, GetBit(bits, i));
        }

        for (var i = 8; i < 15; i++)
        {
            SetFormatModule(modules, isFunction, 8, size - 15 + i, GetBit(bits, i));
        }

        // Fixed dark module
        SetFormatModule(modules, isFunction, 8, size - 8, true);
    }

    private static void DrawVersionBits(bool[,] modules, int version, bool[,]? isFunction = null)
    {
        var size = modules.GetLength(0);
        var rem = version;
        for (var i = 0; i < 12; i++)
        {
            rem = (rem << 1) ^ ((rem >> 11) * 0x1F25);
        }

        var bits = (version << 12) | rem;

        for (var i = 0; i < 18; i++)
        {
            var dark = GetBit(bits, i);
            var a = size - 11 + (i % 3);
            var b = i / 3;
            SetFormatModule(modules, isFunction, a, b, dark);
            SetFormatModule(modules, isFunction, b, a, dark);
        }
    }

    private static void DrawCodewords(bool[,] modules, bool[,] isFunction, byte[] data)
    {
        var size = modules.GetLength(0);
        var bitIndex = 0;
        var totalBits = data.Length * 8;

        for (var right = size - 1; right >= 1; right -= 2)
        {
            if (right == 6)
            {
                right = 5;
            }

            for (var vert = 0; vert < size; vert++)
            {
                for (var j = 0; j < 2; j++)
                {
                    var x = right - j;
                    var upward = ((right + 1) & 2) == 0;
                    var y = upward ? size - 1 - vert : vert;

                    if (!isFunction[y, x] && bitIndex < totalBits)
                    {
                        modules[y, x] = ((data[bitIndex >> 3] >> (7 - (bitIndex & 7))) & 1) != 0;
                        bitIndex++;
                    }
                }
            }
        }
    }

    private static void ApplyMask(bool[,] modules, bool[,] isFunction, int mask)
    {
        var size = modules.GetLength(0);
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                if (isFunction[y, x])
                {
                    continue;
                }

                var invert = mask switch
                {
                    0 => (x + y) % 2 == 0,
                    1 => y % 2 == 0,
                    2 => x % 3 == 0,
                    3 => (x + y) % 3 == 0,
                    4 => ((x / 3) + (y / 2)) % 2 == 0,
                    5 => ((x * y) % 2) + ((x * y) % 3) == 0,
                    6 => (((x * y) % 2) + ((x * y) % 3)) % 2 == 0,
                    7 => (((x + y) % 2) + ((x * y) % 3)) % 2 == 0,
                    _ => false
                };

                if (invert)
                {
                    modules[y, x] = !modules[y, x];
                }
            }
        }
    }

    private static int ComputePenaltyScore(bool[,] modules)
    {
        var size = modules.GetLength(0);
        var penalty = 0;

        // Rule 1: adjacent same-colored modules in rows and columns
        for (var y = 0; y < size; y++)
        {
            var runColor = modules[y, 0];
            var runLen = 1;
            for (var x = 1; x < size; x++)
            {
                if (modules[y, x] == runColor)
                {
                    runLen++;
                }
                else
                {
                    if (runLen >= 5)
                    {
                        penalty += 3 + (runLen - 5);
                    }

                    runColor = modules[y, x];
                    runLen = 1;
                }
            }

            if (runLen >= 5)
            {
                penalty += 3 + (runLen - 5);
            }
        }

        for (var x = 0; x < size; x++)
        {
            var runColor = modules[0, x];
            var runLen = 1;
            for (var y = 1; y < size; y++)
            {
                if (modules[y, x] == runColor)
                {
                    runLen++;
                }
                else
                {
                    if (runLen >= 5)
                    {
                        penalty += 3 + (runLen - 5);
                    }

                    runColor = modules[y, x];
                    runLen = 1;
                }
            }

            if (runLen >= 5)
            {
                penalty += 3 + (runLen - 5);
            }
        }

        // Rule 2: 2x2 same-colored blocks
        for (var y = 0; y < size - 1; y++)
        {
            for (var x = 0; x < size - 1; x++)
            {
                var c = modules[y, x];
                if (c == modules[y, x + 1] && c == modules[y + 1, x] && c == modules[y + 1, x + 1])
                {
                    penalty += 3;
                }
            }
        }

        // Rule 4: balance of dark/light modules
        var darkCount = 0;
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                if (modules[y, x])
                {
                    darkCount++;
                }
            }
        }

        var total = size * size;
        var k = Math.Abs((darkCount * 20) - (total * 10)) / total;
        penalty += k * 10;

        return penalty;
    }

    private static void SetFunctionModule(bool[,] modules, bool[,] isFunction, int x, int y, bool dark)
    {
        modules[y, x] = dark;
        isFunction[y, x] = true;
    }

    private static void SetFormatModule(bool[,] modules, bool[,]? isFunction, int x, int y, bool dark)
    {
        modules[y, x] = dark;
        if (isFunction is not null)
        {
            isFunction[y, x] = true;
        }
    }

    private static void AppendBits(List<bool> bits, int value, int length)
    {
        for (var i = length - 1; i >= 0; i--)
        {
            bits.Add(((value >> i) & 1) != 0);
        }
    }

    private static bool GetBit(int value, int bitIndex) => ((value >> bitIndex) & 1) != 0;
}
