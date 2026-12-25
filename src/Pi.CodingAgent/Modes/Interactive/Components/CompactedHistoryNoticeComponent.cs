// ============================================================================
// Notice at the top of a chat redrawn after a live compaction, saying earlier
// messages are gone. Port of modes/interactive/components/compacted-history-notice.ts
// ============================================================================

using Pi.Tui.Components;

namespace Pi.CodingAgent.Modes.Interactive.Components;

/// <summary>
/// 实时压缩重绘后放在对话顶部的提示框，说明更早的消息已压缩到下方摘要中。
/// 与 <see cref="CompactionSummaryMessageComponent"/> 采用同一背景与配色，成对呼应（#13381）。
/// </summary>
public sealed class CompactedHistoryNoticeComponent : Box, IOutputPadSettable
{
    public CompactedHistoryNoticeComponent(long tokensBefore, int outputPad = 1)
        : base(outputPad, 1, t => ThemeRuntime.Current.Bg("customMessageBg", t))
    {
        var tokens = Utils.JsNumber.ToLocaleString(tokensBefore);
        AddChild(new ThemedText(
            () => ThemeRuntime.Current.Fg("customMessageLabel", "\x1b[1m[earlier messages compacted]\x1b[22m"),
            0,
            0));
        AddChild(new Spacer(1));
        AddChild(new ThemedText(
            () => ThemeRuntime.Current.Fg(
                    "customMessageText",
                    $"Messages before this point ({tokens} tokens) were compacted into the summary below. ")
                + ThemeRuntime.Current.Fg("dim", "/tree shows the full history."),
            0,
            0));
    }

    public void SetOutputPad(int outputPad) => SetPaddingX(outputPad);
}
