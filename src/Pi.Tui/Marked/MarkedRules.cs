using System.Text.RegularExpressions;

namespace Pi.Tui.Marked;

// Ported from marked v18.0.5 (packages/coding-agent/src/core/export-html/vendor/marked.min.js).
// Regex sources and flags were captured from the live module, so they are byte-exact; only the JS
// flags are mapped (g -> a Match loop, u -> implicit in .NET). Only the gfm rule sets are emitted:
// marked builds them as `{ ...normal, <gfm overrides> }`, so each one is already self-contained, and
// components/markdown.ts runs marked with the default options (gfm: true, breaks: false).

/// <summary>Block-level rules (marked `rules.block.gfm`).</summary>
public sealed partial class MarkedBlockRulesGfm
{
    public Regex Blockquote { get; } = BlockquoteRegex();

    [GeneratedRegex(@"^( {0,3}> ?(([^\n]+(?:\n(?! {0,3}((?:-[\t ]*){3,}|(?:_[ \t]*){3,}|(?:\*[ \t]*){3,})(?:\n+|$)| {0,3}#{1,6}(?:\s|$)| {0,3}>| {0,3}(?:`{3,}(?=[^`\n]*\n)|~{3,})[^\n]*\n| {0,3}(?:[*+-]|1[.)])[ \t]+[^ \t\n]|<\/?(?:address|article|aside|base|basefont|blockquote|body|caption|center|col|colgroup|dd|details|dialog|dir|div|dl|dt|fieldset|figcaption|figure|footer|form|frame|frameset|h[1-6]|head|header|hr|html|iframe|legend|li|link|main|menu|menuitem|meta|nav|noframes|ol|optgroup|option|p|param|search|section|summary|table|tbody|td|tfoot|th|thead|title|tr|track|ul)(?: +|\n|\/?>)|<(?:script|pre|style|textarea|!--)| +\n)[^\n]+)*)|[^\n]*)(?:\n|$))+")]
    private static partial Regex BlockquoteRegex();

    public Regex Code { get; } = CodeRegex();

    [GeneratedRegex(@"^((?: {4}| {0,3}\t)[^\n]+(?:\n(?:[ \t]*(?:\n|$))*)?)+")]
    private static partial Regex CodeRegex();

    public Regex Def { get; } = DefRegex();

    [GeneratedRegex(@"^ {0,3}\[((?!\s*\])(?:\\[\s\S]|[^\[\]\\])+)\]: *(?:\n[ \t]*)?([^<\s][^\s]*|<.*?>)(?:(?: +(?:\n[ \t]*)?| *\n[ \t]*)((?:""(?:\\""?|[^""\\])*""|'[^'\n]*(?:\n[^'\n]+)*\n?'|\([^()]*\))))? *(?:\n+|$)")]
    private static partial Regex DefRegex();

    public Regex Fences { get; } = FencesRegex();

    [GeneratedRegex(@"^ {0,3}(`{3,}(?=[^`\n]*(?:\n|$))|~{3,})([^\n]*)(?:\n|$)(?:|([\s\S]*?)(?:\n|$))(?: {0,3}\1[~`]* *(?=\n|$)|$)")]
    private static partial Regex FencesRegex();

    public Regex Heading { get; } = HeadingRegex();

    [GeneratedRegex(@"^ {0,3}(#{1,6})(?=\s|$)(.*)(?:\n+|$)")]
    private static partial Regex HeadingRegex();

    public Regex Hr { get; } = HrRegex();

    [GeneratedRegex(@"^ {0,3}((?:-[\t ]*){3,}|(?:_[ \t]*){3,}|(?:\*[ \t]*){3,})(?:\n+|$)")]
    private static partial Regex HrRegex();

    public Regex Html { get; } = HtmlRegex();

    [GeneratedRegex(@"^ {0,3}(?:<(script|pre|style|textarea)[\s>][\s\S]*?(?:<\/\1>[^\n]*\n+|$)|<!--(?:-?>|[\s\S]*?(?:-->|$))[^\n]*(\n+|$)|<\?[\s\S]*?(?:\?>\n*|$)|<![A-Z][\s\S]*?(?:>\n*|$)|<!\[CDATA\[[\s\S]*?(?:\]\]>\n*|$)|<\/?(address|article|aside|base|basefont|blockquote|body|caption|center|col|colgroup|dd|details|dialog|dir|div|dl|dt|fieldset|figcaption|figure|footer|form|frame|frameset|h[1-6]|head|header|hr|html|iframe|legend|li|link|main|menu|menuitem|meta|nav|noframes|ol|optgroup|option|p|param|search|section|summary|table|tbody|td|tfoot|th|thead|title|tr|track|ul)(?: +|\n|\/?>)[\s\S]*?(?:(?:\n[ 	]*)+\n|$)|<(?!script|pre|style|textarea)([a-z][\w-]*)(?: +[a-zA-Z:_][\w.:-]*(?: *= *""[^""\n]*""| *= *'[^'\n]*'| *= *[^\s""'=<>`]+)?)*? *\/?>(?=[ \t]*(?:\n|$))[\s\S]*?(?:(?:\n[ 	]*)+\n|$)|<\/(?!script|pre|style|textarea)[a-z][\w-]*\s*>(?=[ \t]*(?:\n|$))[\s\S]*?(?:(?:\n[ 	]*)+\n|$))", RegexOptions.IgnoreCase)]
    private static partial Regex HtmlRegex();

    public Regex Lheading { get; } = LheadingRegex();

    [GeneratedRegex(@"^(?! {0,3}(?:[*+-]|\d{1,9}[.)]) |(?: {4}| {0,3}\t)| {0,3}(?:`{3,}|~{3,})| {0,3}>| {0,3}#{1,6}| {0,3}<[^\n>]+>\n| {0,3}\|?(?:[:\- ]*\|)+[\:\- ]*\n)((?:.|\n(?!\s*?\n| {0,3}(?:[*+-]|\d{1,9}[.)]) |(?: {4}| {0,3}\t)| {0,3}(?:`{3,}|~{3,})| {0,3}>| {0,3}#{1,6}| {0,3}<[^\n>]+>\n| {0,3}\|?(?:[:\- ]*\|)+[\:\- ]*\n))+?)\n {0,3}(=+|-+) *(?:\n+|$)")]
    private static partial Regex LheadingRegex();

    public Regex List { get; } = ListRegex();

    [GeneratedRegex(@"^( {0,3}(?:[*+-]|\d{1,9}[.)]))([ \t][^\n]*?)?(?:\n|$)")]
    private static partial Regex ListRegex();

    public Regex Newline { get; } = NewlineRegex();

    [GeneratedRegex(@"^(?:[ \t]*(?:\n|$))+")]
    private static partial Regex NewlineRegex();

    public Regex Paragraph { get; } = ParagraphRegex();

    [GeneratedRegex(@"^([^\n]+(?:\n(?! {0,3}((?:-[\t ]*){3,}|(?:_[ \t]*){3,}|(?:\*[ \t]*){3,})(?:\n+|$)| {0,3}#{1,6}(?:\s|$)| {0,3}>| {0,3}(?:`{3,}(?=[^`\n]*\n)|~{3,})[^\n]*\n| {0,3}(?:[*+-]|1[.)])[ \t]+[^ \t\n]|<\/?(?:address|article|aside|base|basefont|blockquote|body|caption|center|col|colgroup|dd|details|dialog|dir|div|dl|dt|fieldset|figcaption|figure|footer|form|frame|frameset|h[1-6]|head|header|hr|html|iframe|legend|li|link|main|menu|menuitem|meta|nav|noframes|ol|optgroup|option|p|param|search|section|summary|table|tbody|td|tfoot|th|thead|title|tr|track|ul)(?: +|\n|\/?>)|<(?:script|pre|style|textarea|!--)| *([^\n ].*)\n {0,3}((?:\| *)?:?-+:? *(?:\| *:?-+:? *)*(?:\| *)?)(?:\n((?:(?! *\n| {0,3}((?:-[\t ]*){3,}|(?:_[ \t]*){3,}|(?:\*[ \t]*){3,})(?:\n+|$)| {0,3}#{1,6}(?:\s|$)| {0,3}>|(?: {4}| {0,3}	)[^\n]| {0,3}(?:`{3,}(?=[^`\n]*\n)|~{3,})[^\n]*\n| {0,3}(?:[*+-]|1[.)])[ \t]|<\/?(?:address|article|aside|base|basefont|blockquote|body|caption|center|col|colgroup|dd|details|dialog|dir|div|dl|dt|fieldset|figcaption|figure|footer|form|frame|frameset|h[1-6]|head|header|hr|html|iframe|legend|li|link|main|menu|menuitem|meta|nav|noframes|ol|optgroup|option|p|param|search|section|summary|table|tbody|td|tfoot|th|thead|title|tr|track|ul)(?: +|\n|\/?>)|<(?:script|pre|style|textarea|!--)).*(?:\n|$))*)\n*|$)| +\n)[^\n]+)*)")]
    private static partial Regex ParagraphRegex();

    public Regex Table { get; } = TableRegex();

    [GeneratedRegex(@"^ *([^\n ].*)\n {0,3}((?:\| *)?:?-+:? *(?:\| *:?-+:? *)*(?:\| *)?)(?:\n((?:(?! *\n| {0,3}((?:-[\t ]*){3,}|(?:_[ \t]*){3,}|(?:\*[ \t]*){3,})(?:\n+|$)| {0,3}#{1,6}(?:\s|$)| {0,3}>|(?: {4}| {0,3}	)[^\n]| {0,3}(?:`{3,}(?=[^`\n]*\n)|~{3,})[^\n]*\n| {0,3}(?:[*+-]|1[.)])[ \t]|<\/?(?:address|article|aside|base|basefont|blockquote|body|caption|center|col|colgroup|dd|details|dialog|dir|div|dl|dt|fieldset|figcaption|figure|footer|form|frame|frameset|h[1-6]|head|header|hr|html|iframe|legend|li|link|main|menu|menuitem|meta|nav|noframes|ol|optgroup|option|p|param|search|section|summary|table|tbody|td|tfoot|th|thead|title|tr|track|ul)(?: +|\n|\/?>)|<(?:script|pre|style|textarea|!--)).*(?:\n|$))*)\n*|$)")]
    private static partial Regex TableRegex();

    public Regex Text { get; } = TextRegex();

    [GeneratedRegex(@"^[^\n]+")]
    private static partial Regex TextRegex();
}

/// <summary>Inline rules (marked `rules.inline.gfm`).</summary>
public sealed partial class MarkedInlineRulesGfm
{
    public Regex Backpedal { get; } = BackpedalRegex();

    [GeneratedRegex(@"(?:[^?!.,:;*_'""~()&]+|\([^)]*\)|&(?![a-zA-Z0-9]+;$)|[?!.,:;*_'""~)]+(?!$))+")]
    private static partial Regex BackpedalRegex();

    public Regex AnyPunctuation { get; } = AnyPunctuationRegex();

    [GeneratedRegex(@"\\([\p{P}\p{S}])")]
    private static partial Regex AnyPunctuationRegex();

    public Regex Autolink { get; } = AutolinkRegex();

    [GeneratedRegex(@"^<([a-zA-Z][a-zA-Z0-9+.-]{1,31}:[^\s\x00-\x1f<>]*|[a-zA-Z0-9.!#$%&'*+/=?_`{|}~-]+(@)[a-zA-Z0-9](?:[a-zA-Z0-9-]{0,61}[a-zA-Z0-9])?(?:\.[a-zA-Z0-9](?:[a-zA-Z0-9-]{0,61}[a-zA-Z0-9])?)+(?![-_]))>")]
    private static partial Regex AutolinkRegex();

    public Regex BlockSkip { get; } = BlockSkipRegex();

    [GeneratedRegex(@"\[(?:[^\[\]`]|(?<a>`+)[^`]+\k<a>(?!`))*?\]\((?:\\[\s\S]|[^\\\(\)]|\((?:\\[\s\S]|[^\\\(\)])*\))*\)|(?<!`)()(?<b>`+)[^`]+\k<b>(?!`)|<(?! )[^<>]*?>")]
    private static partial Regex BlockSkipRegex();

    public Regex Br { get; } = BrRegex();

    [GeneratedRegex(@"^( {2,}|\\)\n(?!\s*$)")]
    private static partial Regex BrRegex();

    public Regex Code { get; } = CodeRegex();

    [GeneratedRegex(@"^(`+)([^`]|[^`][\s\S]*?[^`])\1(?!`)")]
    private static partial Regex CodeRegex();

    public Regex Del { get; } = DelRegex();

    [GeneratedRegex(@"^(~~?)(?=[^\s~])((?:\\[\s\S]|[^\\])*?(?:\\[\s\S]|[^\s~\\]))\1(?=[^~]|$)")]
    private static partial Regex DelRegex();

    public Regex DelLDelim { get; } = DelLDelimRegex();

    [GeneratedRegex(@"^~~?(?:((?!~)[\p{P}\p{S}])|[^\s~])")]
    private static partial Regex DelLDelimRegex();

    public Regex DelRDelim { get; } = DelRDelimRegex();

    [GeneratedRegex(@"^[^~]+(?=[^~])|(?!~)[\p{P}\p{S}](~~?)(?=[\s]|$)|[^\s\p{P}\p{S}](~~?)(?!~)(?=[\s\p{P}\p{S}]|$)|(?!~)[\s\p{P}\p{S}](~~?)(?=[^\s\p{P}\p{S}])|[\s](~~?)(?!~)(?=[\p{P}\p{S}])|(?!~)[\p{P}\p{S}](~~?)(?!~)(?=[\p{P}\p{S}])|[^\s\p{P}\p{S}](~~?)(?=[^\s\p{P}\p{S}])")]
    private static partial Regex DelRDelimRegex();

    public Regex EmStrongLDelim { get; } = EmStrongLDelimRegex();

    [GeneratedRegex(@"^(?:\*+(?:((?!\*)(?!~)[\p{P}\p{S}])|([^\s*]))?)|^_+(?:((?!_)(?!~)[\p{P}\p{S}])|([^\s_]))?")]
    private static partial Regex EmStrongLDelimRegex();

    public Regex EmStrongRDelimAst { get; } = EmStrongRDelimAstRegex();

    [GeneratedRegex(@"^[^_*]*?__[^_*]*?\*[^_*]*?(?=__)|[^*]+(?=[^*])|(?!\*)(?!~)[\p{P}\p{S}](\*+)(?=[\s]|$)|(?:[^\s\p{P}\p{S}]|~)(\*+)(?!\*)(?=(?!~)[\s\p{P}\p{S}]|$)|(?!\*)(?!~)[\s\p{P}\p{S}](\*+)(?=(?:[^\s\p{P}\p{S}]|~))|[\s](\*+)(?!\*)(?=(?!~)[\p{P}\p{S}])|(?!\*)(?!~)[\p{P}\p{S}](\*+)(?!\*)(?=(?!~)[\p{P}\p{S}])|(?:[^\s\p{P}\p{S}]|~)(\*+)(?=(?:[^\s\p{P}\p{S}]|~))")]
    private static partial Regex EmStrongRDelimAstRegex();

    public Regex EmStrongRDelimUnd { get; } = EmStrongRDelimUndRegex();

    [GeneratedRegex(@"^[^_*]*?\*\*[^_*]*?_[^_*]*?(?=\*\*)|[^_]+(?=[^_])|(?!_)[\p{P}\p{S}](_+)(?=[\s]|$)|[^\s\p{P}\p{S}](_+)(?!_)(?=[\s\p{P}\p{S}]|$)|(?!_)[\s\p{P}\p{S}](_+)(?=[^\s\p{P}\p{S}])|[\s](_+)(?!_)(?=[\p{P}\p{S}])|(?!_)[\p{P}\p{S}](_+)(?!_)(?=[\p{P}\p{S}])")]
    private static partial Regex EmStrongRDelimUndRegex();

    public Regex Escape { get; } = EscapeRegex();

    [GeneratedRegex(@"^\\([!""#$%&'()*+,\-./:;<=>?@\[\]\\^_`{|}~])")]
    private static partial Regex EscapeRegex();

    public Regex Link { get; } = LinkRegex();

    [GeneratedRegex(@"^!?\[((?:\[(?:\\[\s\S]|[^\[\]\\])*\]|\\[\s\S]|`+(?!`)[^`]*?`+(?!`)|``+(?=\])|[^\[\]\\`])*?)\]\(\s*(<(?:\\.|[^\n<>\\])+>|[^ \t\n\x00-\x1f]*)(?:(?:[ \t]+(?:\n[ \t]*)?|\n[ \t]*)(""(?:\\""?|[^""\\])*""|'(?:\\'?|[^'\\])*'|\((?:\\\)?|[^)\\])*\)))?\s*\)")]
    private static partial Regex LinkRegex();

    public Regex Nolink { get; } = NolinkRegex();

    [GeneratedRegex(@"^!?\[((?!\s*\])(?:\\[\s\S]|[^\[\]\\])+)\](?:\[\])?")]
    private static partial Regex NolinkRegex();

    public Regex Punctuation { get; } = PunctuationRegex();

    [GeneratedRegex(@"^((?![*_])[\s\p{P}\p{S}])")]
    private static partial Regex PunctuationRegex();

    public Regex Reflink { get; } = ReflinkRegex();

    [GeneratedRegex(@"^!?\[((?:\[(?:\\[\s\S]|[^\[\]\\])*\]|\\[\s\S]|`+(?!`)[^`]*?`+(?!`)|``+(?=\])|[^\[\]\\`])*?)\]\[((?!\s*\])(?:\\[\s\S]|[^\[\]\\])+)\]")]
    private static partial Regex ReflinkRegex();

    public Regex ReflinkSearch { get; } = ReflinkSearchRegex();

    [GeneratedRegex(@"!?\[((?:\[(?:\\[\s\S]|[^\[\]\\])*\]|\\[\s\S]|`+(?!`)[^`]*?`+(?!`)|``+(?=\])|[^\[\]\\`])*?)\]\[((?!\s*\])(?:\\[\s\S]|[^\[\]\\])+)\]|!?\[((?!\s*\])(?:\\[\s\S]|[^\[\]\\])+)\](?:\[\])?(?!\()")]
    private static partial Regex ReflinkSearchRegex();

    public Regex Tag { get; } = TagRegex();

    [GeneratedRegex(@"^<!--(?:-?>|[\s\S]*?-->)|^<\/[a-zA-Z][\w:-]*\s*>|^<[a-zA-Z][\w-]*(?:\s+[a-zA-Z:_][\w.:-]*(?:\s*=\s*""[^""]*""|\s*=\s*'[^']*'|\s*=\s*[^\s""'=<>`]+)?)*?\s*\/?>|^<\?[\s\S]*?\?>|^<![a-zA-Z]+\s[\s\S]*?>|^<!\[CDATA\[[\s\S]*?\]\]>")]
    private static partial Regex TagRegex();

    public Regex Text { get; } = TextRegex();

    [GeneratedRegex(@"^([`~]+|[^`~])(?:(?= {2,}\n)|(?=[a-zA-Z0-9.!#$%&'*+\/=?_`{\|}~-]+@)|[\s\S]*?(?:(?=[\\<!\[`*~_]|\b_|[hH][tT][tT][pP][sS]?|[fF][tT][pP]:\/\/|www\.|$)|[^ ](?= {2,}\n)|[^a-zA-Z0-9.!#$%&'*+\/=?_`{\|}~-](?=[a-zA-Z0-9.!#$%&'*+\/=?_`{\|}~-]+@)))")]
    private static partial Regex TextRegex();

    public Regex Url { get; } = UrlRegex();

    [GeneratedRegex(@"^((?:[hH][tT][tT][pP][sS]?|[fF][tT][pP]):\/\/|www\.)(?:[a-zA-Z0-9\-]+\.?)+[^\s<]*|^[A-Za-z0-9._+-]+(@)[a-zA-Z0-9-_]+(?:\.[a-zA-Z0-9-_]*[a-zA-Z0-9])+(?![-_])")]
    private static partial Regex UrlRegex();
}

/// <summary>Shared non-level rules (marked `rules.other`).</summary>
public sealed partial class MarkedOtherRules
{
    public Regex CodeRemoveIndent { get; } = CodeRemoveIndentRegex();

    [GeneratedRegex(@"^(?: {1,4}| {0,3}\t)", RegexOptions.Multiline)]
    private static partial Regex CodeRemoveIndentRegex();

    public Regex OutputLinkReplace { get; } = OutputLinkReplaceRegex();

    [GeneratedRegex(@"\\([\[\]])")]
    private static partial Regex OutputLinkReplaceRegex();

    public Regex IndentCodeCompensation { get; } = IndentCodeCompensationRegex();

    [GeneratedRegex(@"^(\s+)(?:```)")]
    private static partial Regex IndentCodeCompensationRegex();

    public Regex BeginningSpace { get; } = BeginningSpaceRegex();

    [GeneratedRegex(@"^\s+")]
    private static partial Regex BeginningSpaceRegex();

    public Regex EndingHash { get; } = EndingHashRegex();

    [GeneratedRegex(@"#$")]
    private static partial Regex EndingHashRegex();

    public Regex StartingSpaceChar { get; } = StartingSpaceCharRegex();

    [GeneratedRegex(@"^ ")]
    private static partial Regex StartingSpaceCharRegex();

    public Regex EndingSpaceChar { get; } = EndingSpaceCharRegex();

    [GeneratedRegex(@" $")]
    private static partial Regex EndingSpaceCharRegex();

    public Regex NonSpaceChar { get; } = NonSpaceCharRegex();

    [GeneratedRegex(@"[^ ]")]
    private static partial Regex NonSpaceCharRegex();

    public Regex NewLineCharGlobal { get; } = NewLineCharGlobalRegex();

    [GeneratedRegex(@"\n")]
    private static partial Regex NewLineCharGlobalRegex();

    public Regex TabCharGlobal { get; } = TabCharGlobalRegex();

    [GeneratedRegex(@"\t")]
    private static partial Regex TabCharGlobalRegex();

    public Regex MultipleSpaceGlobal { get; } = MultipleSpaceGlobalRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex MultipleSpaceGlobalRegex();

    public Regex BlankLine { get; } = BlankLineRegex();

    [GeneratedRegex(@"^[ \t]*$")]
    private static partial Regex BlankLineRegex();

    public Regex DoubleBlankLine { get; } = DoubleBlankLineRegex();

    [GeneratedRegex(@"\n[ \t]*\n[ \t]*$")]
    private static partial Regex DoubleBlankLineRegex();

    public Regex BlockquoteStart { get; } = BlockquoteStartRegex();

    [GeneratedRegex(@"^ {0,3}>")]
    private static partial Regex BlockquoteStartRegex();

    public Regex BlockquoteSetextReplace { get; } = BlockquoteSetextReplaceRegex();

    [GeneratedRegex(@"\n {0,3}((?:=+|-+) *)(?=\n|$)")]
    private static partial Regex BlockquoteSetextReplaceRegex();

    public Regex BlockquoteSetextReplace2 { get; } = BlockquoteSetextReplace2Regex();

    [GeneratedRegex(@"^ {0,3}>[ \t]?", RegexOptions.Multiline)]
    private static partial Regex BlockquoteSetextReplace2Regex();

    public Regex ListReplaceNesting { get; } = ListReplaceNestingRegex();

    [GeneratedRegex(@"^ {1,4}(?=( {4})*[^ ])")]
    private static partial Regex ListReplaceNestingRegex();

    public Regex ListIsTask { get; } = ListIsTaskRegex();

    [GeneratedRegex(@"^\[[ xX]\] +\S")]
    private static partial Regex ListIsTaskRegex();

    public Regex ListReplaceTask { get; } = ListReplaceTaskRegex();

    [GeneratedRegex(@"^\[[ xX]\] +")]
    private static partial Regex ListReplaceTaskRegex();

    public Regex ListTaskCheckbox { get; } = ListTaskCheckboxRegex();

    [GeneratedRegex(@"\[[ xX]\]")]
    private static partial Regex ListTaskCheckboxRegex();

    public Regex AnyLine { get; } = AnyLineRegex();

    [GeneratedRegex(@"\n.*\n")]
    private static partial Regex AnyLineRegex();

    public Regex HrefBrackets { get; } = HrefBracketsRegex();

    [GeneratedRegex(@"^<(.*)>$")]
    private static partial Regex HrefBracketsRegex();

    public Regex TableDelimiter { get; } = TableDelimiterRegex();

    [GeneratedRegex(@"[:|]")]
    private static partial Regex TableDelimiterRegex();

    public Regex TableAlignChars { get; } = TableAlignCharsRegex();

    [GeneratedRegex(@"^\||\| *$")]
    private static partial Regex TableAlignCharsRegex();

    public Regex TableRowBlankLine { get; } = TableRowBlankLineRegex();

    [GeneratedRegex(@"\n[ \t]*$")]
    private static partial Regex TableRowBlankLineRegex();

    public Regex TableAlignRight { get; } = TableAlignRightRegex();

    [GeneratedRegex(@"^ *-+: *$")]
    private static partial Regex TableAlignRightRegex();

    public Regex TableAlignCenter { get; } = TableAlignCenterRegex();

    [GeneratedRegex(@"^ *:-+: *$")]
    private static partial Regex TableAlignCenterRegex();

    public Regex TableAlignLeft { get; } = TableAlignLeftRegex();

    [GeneratedRegex(@"^ *:-+ *$")]
    private static partial Regex TableAlignLeftRegex();

    public Regex StartATag { get; } = StartATagRegex();

    [GeneratedRegex(@"^<a ", RegexOptions.IgnoreCase)]
    private static partial Regex StartATagRegex();

    public Regex EndATag { get; } = EndATagRegex();

    [GeneratedRegex(@"^<\/a>", RegexOptions.IgnoreCase)]
    private static partial Regex EndATagRegex();

    public Regex StartPreScriptTag { get; } = StartPreScriptTagRegex();

    [GeneratedRegex(@"^<(pre|code|kbd|script)(\s|>)", RegexOptions.IgnoreCase)]
    private static partial Regex StartPreScriptTagRegex();

    public Regex EndPreScriptTag { get; } = EndPreScriptTagRegex();

    [GeneratedRegex(@"^<\/(pre|code|kbd|script)(\s|>)", RegexOptions.IgnoreCase)]
    private static partial Regex EndPreScriptTagRegex();

    public Regex StartAngleBracket { get; } = StartAngleBracketRegex();

    [GeneratedRegex(@"^<")]
    private static partial Regex StartAngleBracketRegex();

    public Regex EndAngleBracket { get; } = EndAngleBracketRegex();

    [GeneratedRegex(@">$")]
    private static partial Regex EndAngleBracketRegex();

    public Regex PedanticHrefTitle { get; } = PedanticHrefTitleRegex();

    [GeneratedRegex(@"^([^'""]*[^\s])\s+(['""])(.*)\2")]
    private static partial Regex PedanticHrefTitleRegex();

    public Regex UnicodeAlphaNumeric { get; } = UnicodeAlphaNumericRegex();

    [GeneratedRegex(@"[\p{L}\p{N}]")]
    private static partial Regex UnicodeAlphaNumericRegex();

    public Regex EscapeTest { get; } = EscapeTestRegex();

    [GeneratedRegex(@"[&<>""']")]
    private static partial Regex EscapeTestRegex();

    public Regex EscapeReplace { get; } = EscapeReplaceRegex();

    [GeneratedRegex(@"[&<>""']")]
    private static partial Regex EscapeReplaceRegex();

    public Regex EscapeTestNoEncode { get; } = EscapeTestNoEncodeRegex();

    [GeneratedRegex(@"[<>""']|&(?!(#\d{1,7}|#[Xx][a-fA-F0-9]{1,6}|\w+);)")]
    private static partial Regex EscapeTestNoEncodeRegex();

    public Regex EscapeReplaceNoEncode { get; } = EscapeReplaceNoEncodeRegex();

    [GeneratedRegex(@"[<>""']|&(?!(#\d{1,7}|#[Xx][a-fA-F0-9]{1,6}|\w+);)")]
    private static partial Regex EscapeReplaceNoEncodeRegex();

    public Regex Caret { get; } = CaretRegex();

    [GeneratedRegex(@"(^|[^\[])\^")]
    private static partial Regex CaretRegex();

    public Regex PercentDecode { get; } = PercentDecodeRegex();

    [GeneratedRegex(@"%25")]
    private static partial Regex PercentDecodeRegex();

    public Regex FindPipe { get; } = FindPipeRegex();

    [GeneratedRegex(@"\|")]
    private static partial Regex FindPipeRegex();

    public Regex SplitPipe { get; } = SplitPipeRegex();

    [GeneratedRegex(@" \|")]
    private static partial Regex SplitPipeRegex();

    public Regex SlashPipe { get; } = SlashPipeRegex();

    [GeneratedRegex(@"\\\|")]
    private static partial Regex SlashPipeRegex();

    public Regex CarriageReturn { get; } = CarriageReturnRegex();

    [GeneratedRegex(@"\r\n|\r")]
    private static partial Regex CarriageReturnRegex();

    public Regex SpaceLine { get; } = SpaceLineRegex();

    [GeneratedRegex(@"^ +$", RegexOptions.Multiline)]
    private static partial Regex SpaceLineRegex();

    public Regex NotSpaceStart { get; } = NotSpaceStartRegex();

    [GeneratedRegex(@"^\S*")]
    private static partial Regex NotSpaceStartRegex();

    public Regex EndingNewline { get; } = EndingNewlineRegex();

    [GeneratedRegex(@"\n$")]
    private static partial Regex EndingNewlineRegex();

    // ------------------------------------------------------------------
    // Regex factories. marked memoizes these behind `E()`, which caches by
    // Math.max(0, Math.min(3, indent - 1)) - so every indent above 4 shares one entry.
    // ------------------------------------------------------------------

    /// <summary>Port of marked's <c>listItemRegex</c> (the only factory that is not memoized).</summary>
    public Regex ListItemRegex(string bullet) => new($"^( {{0,3}}{bullet})((?:[\t ][^\n]*)?(?:\n|$))");

    private readonly Regex?[] _nextBulletCache = new Regex?[4];
    private readonly Regex?[] _hrCache = new Regex?[4];
    private readonly Regex?[] _fencesBeginCache = new Regex?[4];
    private readonly Regex?[] _headingBeginCache = new Regex?[4];
    private readonly Regex?[] _htmlBeginCache = new Regex?[4];
    private readonly Regex?[] _blockquoteBeginCache = new Regex?[4];

    private static int MemoSlot(int indent) => Math.Max(0, Math.Min(3, indent - 1));

    public Regex NextBulletRegex(int indent)
    {
        var slot = MemoSlot(indent);
        return _nextBulletCache[slot] ??= new Regex($"^ {{0,{slot}}}(?:[*+-]|\\d{{1,9}}[.)])((?:[ \t][^\n]*)?(?:\n|$))");
    }

    public Regex HrRegex(int indent)
    {
        var slot = MemoSlot(indent);
        return _hrCache[slot] ??= new Regex($"^ {{0,{slot}}}((?:- *){{3,}}|(?:_ *){{3,}}|(?:\\* *){{3,}})(?:\\n+|$)");
    }

    public Regex FencesBeginRegex(int indent)
    {
        var slot = MemoSlot(indent);
        return _fencesBeginCache[slot] ??= new Regex($"^ {{0,{slot}}}(?:```|~~~)");
    }

    public Regex HeadingBeginRegex(int indent)
    {
        var slot = MemoSlot(indent);
        return _headingBeginCache[slot] ??= new Regex($"^ {{0,{slot}}}#");
    }

    public Regex HtmlBeginRegex(int indent)
    {
        var slot = MemoSlot(indent);
        return _htmlBeginCache[slot] ??= new Regex($"^ {{0,{slot}}}<(?:[a-z].*>|!--)", RegexOptions.IgnoreCase);
    }

    public Regex BlockquoteBeginRegex(int indent)
    {
        var slot = MemoSlot(indent);
        return _blockquoteBeginCache[slot] ??= new Regex($"^ {{0,{slot}}}>");
    }
}

/// <summary>The three rule sets a tokenizer uses (port of marked's <c>rules</c>).</summary>
public sealed class MarkedRules
{
    public required MarkedOtherRules Other { get; init; }

    public required MarkedBlockRulesGfm Block { get; init; }

    public required MarkedInlineRulesGfm Inline { get; init; }

    /// <summary>The rule set marked selects for the default options used by <c>components/markdown.ts</c>.</summary>
    public static MarkedRules CreateDefault() => new()
    {
        Other = new MarkedOtherRules(),
        Block = new MarkedBlockRulesGfm(),
        Inline = new MarkedInlineRulesGfm(),
    };

    /// <summary>
    /// Shared default instance. <see cref="System.Text.RegularExpressions.Regex"/> matching is thread-safe,
    /// so one instance can back every tokenizer, which also keeps marked's memoized factories warm.
    /// </summary>
    public static MarkedRules Default { get; } = CreateDefault();
}
