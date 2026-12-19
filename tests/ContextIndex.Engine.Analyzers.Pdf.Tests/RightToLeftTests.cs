// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text;
using ContextIndex.Engine.Sources;

namespace ContextIndex.Engine.Analyzers.Pdf.Tests;

/// <summary>
/// Right-to-left text of PDF files. The stored lines are what PdfPig returns for invented sentences that a browser printed to PDF: visual
/// order, Arabic in presentation forms (an editor shows them joined and reversed, as the PDF draws them). Every character is one glyph of
/// the test file.
/// </summary>
public sealed class RightToLeftTests
{
    private static async Task<string> ReadAsync(IReadOnlyList<IReadOnlyList<string>> lines, bool rightToLeft = false, IReadOnlyDictionary<string, string>? actual = null)
    {
        await using var content = SourceContent.FromStream(new MemoryStream(PdfFile.Glyphs(lines, rightToLeft, actual)));
        var document = await PdfAnalyzers.Create()[0].AnalyzeAsync(DocumentKind.Pdf, content, TestContext.Current.CancellationToken);
        return string.Join('\n', document.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries)).Normalize(NormalizationForm.FormC);
    }

    private static string[] Glyphs(string visual) => [.. visual.Select(c => c.ToString())];

    [Theory]
    // Arabic, alone and mixed with numbers and Latin words.
    [InlineData(".ﺔﯾﻣوﯾﻟا تﺎﺑﻠطﻟا لﺟﺳ مدﺎﺧﻟا ظﻔﺣﯾ", "يحفظ الخادم سجل الطلبات اليومية.")]
    [InlineData(".2026 مﺎﻋ ﻲﻓ رﯾدﻣﻟا ﻰﻟإ Billing API نﻣ 12 مﻗر رﯾرﻘﺗﻟا لﺻﯾ", "يصل التقرير رقم 12 من Billing API إلى المدير في عام 2026.")]
    [InlineData(".{ب} و [أ] ﺎﺑﻠط ٣٥ ددﻋو ٢٠٢٦ مﺎﻋ", "عام ٢٠٢٦ وعدد ٣٥ طلبا [أ] و {ب}.")]
    // Hebrew has no presentation forms: the positions show the visual order.
    [InlineData(".2026 תנשמ (Orders) תונמזהה תמישר תא רמוש תרשה", "השרת שומר את רשימת ההזמנות (Orders) משנת 2026.")]
    // Persian keeps its own letters.
    [InlineData(".دوﺷ ﯽﻣ هدﺎﺗﺳرﻓ رﯾدﻣ یارﺑ ﮫﺗﻔھ رھ شورﻓ شرازﮔ", "گزارش فروش هر هفته برای مدیر فرستاده می شود.")]
    // A right-to-left word in a left-to-right sentence.
    [InlineData("The Arabic word مدﺎﺧ means server (see page 3).", "The Arabic word خادم means server (see page 3).")]
    public async Task A_line_in_visual_order_is_read_in_logical_order(string visual, string logical) =>
        Assert.Equal(logical.Normalize(NormalizationForm.FormC), await ReadAsync([Glyphs(visual)]));

    [Fact]
    public async Task A_ligature_glyph_keeps_the_order_of_its_letters()
    {
        // Traditional Arabic draws lam, meem and jeem as one glyph.
        var parts = ".مﻼﻋﻺﻟ ﱃوﻷا ﺔﻋﻮﻤلمجا ﰲ ﺪﻳﺪﳉا ﺪﻠلمجا ﻊﻤﻠﻳ".Split("لمج");
        string[] line = [.. parts.SelectMany((part, i) => i == 0 ? Glyphs(part) : ["لمج", .. Glyphs(part)])];
        Assert.Equal(3, parts.Length);
        Assert.Equal("يلمع المجلد الجديد في المجموعة الأولى للإعلام.", await ReadAsync([line]));
    }

    [Fact]
    public async Task The_text_the_file_states_for_a_glyph_replaces_what_the_font_makes_of_it()
    {
        // A yeh without dots and a glyph without a letter, as the Noto fonts have them.
        Assert.Equal("بيت", await ReadAsync([["ت", "\u0649", "\u25CC"]], actual: new Dictionary<string, string> { ["\u0649"] = "ي", ["\u25CC"] = "ب" }));
        // Left-to-right text and a text longer than a word stay what the glyphs say.
        Assert.Equal("بيت A", await ReadAsync([["A", " ", "ت", "ي", "ب"]], actual: new Dictionary<string, string> { ["A"] = "B", ["ي"] = new('س', 65) }));
    }

    [Fact]
    public async Task Text_in_logical_order_and_left_to_right_lines_stay_as_they_are()
    {
        Assert.Equal("يحفظ الخادم السجل.", await ReadAsync([Glyphs("يحفظ الخادم السجل.")], rightToLeft: true));
        Assert.Equal(
            "x = 5 + 3 (12) [ok].\nيحفظ الخادم سجل الطلبات اليومية.",
            await ReadAsync([Glyphs("x = 5 + 3 (12) [ok]."), Glyphs(".ﺔﯾﻣوﯾﻟا تﺎﺑﻠطﻟا لﺟﺳ مدﺎﺧﻟا ظﻔﺣﯾ")]));
    }
}
