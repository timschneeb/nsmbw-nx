using System.Globalization;
using System.Text.RegularExpressions;

namespace Translator.Core.Build;

/// <summary>
/// Adds a frame restore to generated functions that tail-call into the module
/// and return without an epilogue. Newer branch hooks use this shape: the
/// target can return through the caller's saved LR, leaving the caller frame
/// allocated.
/// </summary>
internal static class TailHookFrameRestorer
{
    private static readonly Regex Prologue = new(
        @"^\s*r1 = \(r1 \+ -(?<size>\d+)\);\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex Epilogue = new(
        @"^\s*r1 = \(r1 \+ \d+\);\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex ModuleCall = new(
        @"(?:MKW_STATIC_TRANSLATED_CALL\(|InvokeDirectCpu<)0x(?<target>[0-9A-Fa-f]{8})u",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex R1Declaration = new(
        @"^\s*uint32_t r1 = ctx->gpr\[1\];\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex BlockLabel = new(
        @"^\s*loc_[0-9A-Fa-f]+:\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex LinkRegisterAssignment = new(
        @"^\s*ctx->lr = 0x[0-9A-Fa-f]+u;\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static string Apply(string source, uint moduleCodeBase)
    {
        if (moduleCodeBase == 0 || source.Contains("frameR1", StringComparison.Ordinal))
        {
            return source;
        }

        var lines = source.Replace("\r\n", "\n").Split('\n').ToList();

        var r1DeclarationIndex = -1;
        for (var i = 0; i < lines.Count; ++i)
        {
            if (R1Declaration.IsMatch(lines[i]))
            {
                r1DeclarationIndex = i;
                break;
            }
        }

        if (r1DeclarationIndex < 0)
        {
            return source;
        }

        var prologueIndex = -1;
        var frameSize = 0;
        var prologueCount = 0;
        for (var i = 0; i < lines.Count; ++i)
        {
            var match = Prologue.Match(lines[i]);
            if (!match.Success)
            {
                continue;
            }

            ++prologueCount;
            prologueIndex = i;
            frameSize = int.Parse(match.Groups["size"].Value, CultureInfo.InvariantCulture);
        }

        if (prologueCount != 1 || frameSize <= 0)
        {
            return source;
        }

        foreach (var line in lines)
        {
            if (Epilogue.IsMatch(line))
            {
                return source;
            }
        }

        var lastCallIndex = -1;
        for (var i = 0; i < lines.Count; ++i)
        {
            var match = ModuleCall.Match(lines[i]);
            if (!match.Success)
            {
                continue;
            }

            var target = uint.Parse(match.Groups["target"].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            if (target >= moduleCodeBase)
            {
                lastCallIndex = i;
            }
        }

        if (lastCallIndex < 0)
        {
            return source;
        }

        var blockStart = 0;
        for (var i = lastCallIndex; i >= 0; --i)
        {
            if (BlockLabel.IsMatch(lines[i]))
            {
                blockStart = i;
                break;
            }
        }

        for (var i = blockStart; i < lastCallIndex; ++i)
        {
            if (LinkRegisterAssignment.IsMatch(lines[i]))
            {
                return source;
            }
        }

        var returnIndex = -1;
        for (var i = lastCallIndex + 1; i < lines.Count; ++i)
        {
            if (lines[i].Trim() == "return;")
            {
                returnIndex = i;
                break;
            }
        }

        if (returnIndex < 0)
        {
            return source;
        }

        for (var i = lastCallIndex + 1; i < returnIndex; ++i)
        {
            if (lines[i].Contains("MKW_STATIC_TRANSLATED_CALL(", StringComparison.Ordinal) ||
                lines[i].Contains("InvokeDirectCpu<", StringComparison.Ordinal) ||
                lines[i].Contains("InvokeIndirectCpu", StringComparison.Ordinal))
            {
                return source;
            }
        }

        var guardIndex = -1;
        for (var i = lastCallIndex + 1; i < returnIndex; ++i)
        {
            if (lines[i].Trim() == "ctx->gpr[0] = r0;")
            {
                guardIndex = i;
                break;
            }
        }

        if (guardIndex < 0)
        {
            guardIndex = returnIndex;
        }

        lines.Insert(guardIndex,
            $"    if (r1 == frameR1) {{\n        r1 = (frameR1 + {frameSize.ToString(CultureInfo.InvariantCulture)});\n    }}");
        lines.Insert(prologueIndex + 1, "    frameR1 = r1;");
        lines.Insert(r1DeclarationIndex + 1, "    uint32_t frameR1 = 0;");

        return string.Join('\n', lines);
    }
}
