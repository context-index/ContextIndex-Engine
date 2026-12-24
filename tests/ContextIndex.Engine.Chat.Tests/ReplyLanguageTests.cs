// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Chat.Tests;

/// <summary>The language of the answer: that of the question or a fixed one, and what happens when the model does not support it.</summary>
public sealed class ReplyLanguageTests
{
    private const string Automatic = "- Answer in the language of the user's question.";

    /// <summary>A language no question of these tests is in.</summary>
    private const string Other = "eo";

    public static TheoryData<string, string> Questions => new()
    {
        { "en", "What is the difference between the two reports?" },
        { "en", "How do I restore a backup?" },
        { "de", "Wie kann ich eine Sicherung wiederherstellen?" },
        { "de", "Was ist der Unterschied zwischen den beiden Berichten?" },
        { "de", "Fasse mir bitte den Vertrag zusammen." },
        { "fr", "Quelle est la différence entre les deux rapports ?" },
        { "fr", "Comment puis-je restaurer une sauvegarde ?" },
        { "es", "¿Cuál es la diferencia entre los dos informes?" },
        { "es", "¿Cómo puedo restaurar una copia de seguridad?" },
        { "pt", "Qual é a diferença entre os dois relatórios?" },
        { "pt", "Como posso restaurar uma cópia de segurança?" },
        { "it", "Qual è la differenza tra i due rapporti?" },
        { "it", "Come posso ripristinare un backup?" },
        { "nl", "Wat is het verschil tussen de twee rapporten?" },
        { "sv", "Vad är skillnaden mellan de två rapporterna?" },
        { "da", "Hvad er forskellen mellem de to rapporter?" },
        { "no", "Hva er forskjellen mellom de to rapportene?" },
        { "fi", "Mikä on näiden kahden raportin ero?" },
        { "is", "Hver er munurinn á þessum tveimur skýrslum?" },
        { "pl", "Jaka jest różnica między tymi dwoma raportami?" },
        { "cs", "Jaký je rozdíl mezi těmito dvěma zprávami?" },
        { "sk", "Aký je rozdiel medzi týmito dvoma správami?" },
        { "sl", "Kakšna je razlika med tema dvema poročiloma?" },
        { "hr", "Koja je razlika između ta dva izvještaja?" },
        { "hu", "Mi a különbség a két jelentés között?" },
        { "ro", "Care este diferența dintre cele două rapoarte?" },
        { "sq", "Cili është ndryshimi midis dy raporteve?" },
        { "tr", "İki rapor arasındaki fark nedir?" },
        { "tr", "Yedeği nasıl geri yükleyebilirim?" },
        { "az", "İki hesabat arasında fərq nədir?" },
        { "et", "Mis on nende kahe aruande erinevus?" },
        { "lv", "Kāda ir atšķirība starp šiem diviem ziņojumiem?" },
        { "lt", "Koks yra skirtumas tarp šių dviejų ataskaitų?" },
        { "id", "Apa perbedaan antara kedua laporan ini?" },
        { "vi", "Sự khác biệt giữa hai báo cáo là gì?" },
        { "ca", "Quina és la diferència entre els dos informes?" },
        { "eu", "Zein da bi txostenen arteko aldea?" },
        { "cy", "Beth yw'r gwahaniaeth rhwng y ddau adroddiad?" },
        { "sw", "Ni nini tofauti kati ya ripoti hizi mbili?" },
        { "fil", "Ano ang pagkakaiba ng dalawang ulat?" },
        { "ru", "В чём разница между двумя отчётами?" },
        { "ru", "Как восстановить резервную копию?" },
        { "uk", "Яка різниця між цими двома звітами?" },
        { "be", "Якая розніца паміж гэтымі дзвюма справаздачамі?" },
        { "bg", "Каква е разликата между двата отчета?" },
        { "sr", "Која је разлика између та два извештаја?" },
        { "mk", "Која е разликата меѓу двата извештаи?" },
        { "kk", "Екі есептің арасындағы айырмашылық қандай?" },
        { "el", "Ποια είναι η διαφορά μεταξύ των δύο αναφορών;" },
        { "ar", "ما الفرق بين التقريرين؟" },
        { "ar", "كيف يمكنني استعادة نسخة احتياطية؟" },
        { "fa", "تفاوت بین این دو گزارش چیست؟" },
        { "ur", "ان دونوں رپورٹوں میں کیا فرق ہے؟" },
        { "ps", "د دې دوو راپورونو ترمنځ توپیر څه دی؟" },
        { "ckb", "جیاوازی نێوان ئەم دوو ڕاپۆرتە چییە؟" },
        { "he", "מה ההבדל בין שני הדוחות?" },
        { "hi", "इन दोनों रिपोर्टों में क्या अंतर है?" },
        { "mr", "या दोन अहवालांमध्ये काय फरक आहे?" },
        { "ne", "यी दुई प्रतिवेदनबीच के फरक छ?" },
        { "bn", "দুটি প্রতিবেদনের মধ্যে পার্থক্য কী?" },
        { "ta", "இரண்டு அறிக்கைகளுக்கும் என்ன வித்தியாசம்?" },
        { "te", "రెండు నివేదికల మధ్య తేడా ఏమిటి?" },
        { "gu", "બે અહેવાલો વચ્ચે શું તફાવત છે?" },
        { "th", "รายงานสองฉบับนี้แตกต่างกันอย่างไร" },
        { "ka", "რა განსხვავებაა ამ ორ ანგარიშს შორის?" },
        { "hy", "Ո՞րն է տարբերությունը երկու զեկույցների միջև։" },
        { "am", "በሁለቱ ሪፖርቶች መካከል ያለው ልዩነት ምንድን ነው?" },
        { "zh", "这两份报告之间有什么区别？" },
        { "zh", "這兩份報告之間有什麼區別？" },
        { "ja", "この二つの報告書の違いは何ですか？" },
        { "ko", "두 보고서의 차이점은 무엇입니까?" },
        // Names, code and SQL belong to no language.
        { "de", "Was macht SELECT name FROM dbo.Kunden WHERE id IN (1, 2)?" },
        { "de", "Erkläre mir `what_is_this(the, and, of)` bitte." },
        { "de", "Warum ist das falsch?\n```\nfor each of the items in the list do what is right\n```" },
        { "ar", "كيف أثبت Microsoft SQL Server Management Studio على Windows؟" },
        { "ar", "ما هو الفرق بين inner join وبين left join؟" },
        { "ja", "SQL Serverのバックアップ方法を教えてください" },
        { "ko", "SQL Server 백업은 어떻게 합니까?" },
        { "ru", "Как установить Visual Studio Code на Windows?" },
        { "en", "What does the Arabic word مرحبا mean?" },
        { "en", "Can you explain what the letter α stands for in this formula?" },
        // Typed without the letters of the language, in capitals, or with letters in two parts.
        { "de", "Koennen Sie mir das bitte erklaeren? Ich weiss es nicht." },
        { "tr", "bu nasil yapilir ve neden" },
        { "en", "WHAT IS THE CAPITAL OF FRANCE?" },
        { "fr", "Quelle est la diffe\u0301rence\u00A0?" },
        { "ar", "مَا هُوَ الفَرْقُ بَيْنَ التَّقْرِيرَيْنِ؟" },
    };

    [Theory]
    [MemberData(nameof(Questions))]
    public async Task The_language_of_the_question_is_recognised(string language, string question)
    {
        // The code names the language that was recognised, and nothing runs.
        var (model, retriever) = (Model(Other), new FixedRetriever("text"));
        var chat = new ChatOrchestrator(model, new ChatOptions { Retriever = retriever });
        AssertUnsupported(language, await Assert.ThrowsAsync<ChatFailureException>(() => chat.AskAsync(new ChatTurnRequest(question) { Search = Chat.Scope })));
        Assert.Empty(model.Requests);
        Assert.Empty(retriever.Searched);

        // A model with this language answers, and is told to use the language of the question.
        Assert.Contains(Automatic, await SystemAsync(Model(Other, language), new ChatTurnRequest(question)), StringComparison.Ordinal);
    }

    /// <summary>
    /// Questions as people ask them, written without a look at the word lists: a model that supports the language must never refuse them.
    /// </summary>
    [Theory]
    [InlineData("en", "Any idea who signed off on this?|Give me three reasons to upgrade|Latest invoice from Acme|Which tables store customer addresses?|Is there a limit?|Summarise chapter four|thanks, and the second one?|Compare both contracts")]
    [InlineData("de", "Wer hat das unterschrieben?|Nenne mir drei Gründe für ein Upgrade|Letzte Rechnung von Acme|In welchen Tabellen stehen Kundenadressen?|Gibt es eine Grenze?|Kapitel vier zusammenfassen|danke, und die zweite?|Vergleiche beide Verträge")]
    [InlineData("fr", "Qui a signé ce document ?|Donne-moi trois raisons de mettre à jour|Dernière facture d'Acme|Quelles tables contiennent les adresses des clients ?|Y a-t-il une limite ?|Résumer le chapitre quatre|merci, et la deuxième ?|Compare les deux contrats")]
    [InlineData("es", "¿Quién firmó este documento?|Dame tres razones para actualizar|Última factura de Acme|¿Qué tablas guardan las direcciones de los clientes?|¿Hay un límite?|Resumir el capítulo cuatro|gracias, ¿y la segunda?|Compara los dos contratos")]
    [InlineData("it", "Chi ha firmato questo documento?|Dammi tre motivi per aggiornare|Ultima fattura di Acme|Quali tabelle contengono gli indirizzi dei clienti?|C'è un limite?|Riassumere il capitolo quattro|grazie, e la seconda?|Confronta i due contratti")]
    [InlineData("pt", "Quem assinou este documento?|Dá-me três razões para atualizar|Última fatura da Acme|Que tabelas guardam os endereços dos clientes?|Existe um limite?|Resumir o capítulo quatro|obrigado, e a segunda?|Compara os dois contratos")]
    [InlineData("tr", "Bu belgeyi kim imzaladı?|Yükseltmek için üç neden söyle|Acme'nin son faturası|Müşteri adresleri hangi tablolarda?|Bir sınır var mı?|Dördüncü bölümü özetle|teşekkürler, peki ikincisi?|İki sözleşmeyi karşılaştır")]
    [InlineData("el", "Ποιος υπέγραψε αυτό το έγγραφο;|Πες μου τρεις λόγους για αναβάθμιση|Τελευταίο τιμολόγιο της Acme|Υπάρχει όριο;|ευχαριστώ, και το δεύτερο;")]
    [InlineData("ar", "من وقّع هذه الوثيقة؟|أعطني ثلاثة أسباب للترقية|آخر فاتورة من Acme|ما الجداول التي تخزن عناوين العملاء؟|هل يوجد حد؟|لخص الفصل الرابع|شكرا، والثاني؟|قارن بين العقدين")]
    [InlineData("ru", "Кто подписал этот документ?|Назови три причины обновиться|Последний счёт от Acme|Есть ли ограничение?|Сравни оба договора")]
    [InlineData("fa", "چه کسی این سند را امضا کرد؟|آخرین فاکتور|آیا محدودیتی وجود دارد؟|دو قرارداد را مقایسه کن")]
    [InlineData("zh", "谁签署了这份文件？|给我三个升级的理由|有限制吗？")]
    [InlineData("ja", "この書類に署名したのは誰ですか？|最新の請求書|制限はありますか？|契約比較")]
    public async Task A_supported_language_is_never_refused(string language, string questions)
    {
        var refused = new List<string>();
        foreach (var question in questions.Split('|'))
        {
            try
            {
                await new ChatOrchestrator(Model(language)).AskAsync(new ChatTurnRequest(question));
            }
            catch (ChatFailureException failure)
            {
                refused.Add($"{question} -> {failure.EngineMessage.Args["Language"]}");
            }
        }
        Assert.Empty(refused);
    }

    [Fact]
    public async Task Every_message_is_looked_at_anew()
    {
        var model = Model("de", "ar");
        var chat = new ChatOrchestrator(model);
        await chat.AskAsync(new ChatTurnRequest("Wie ist das Wetter in Bern?"));
        AssertUnsupported("fr", await Assert.ThrowsAsync<ChatFailureException>(() => chat.AskAsync(new ChatTurnRequest("Quel temps fait-il à Berne ?"))));
        await chat.AskAsync(new ChatTurnRequest("كيف هو الطقس في برن اليوم؟"));
        Assert.Equal(2, model.Requests.Count);
    }

    [Theory]
    [InlineData("OK")]
    [InlineData("Microsoft Excel 2024")]
    [InlineData("42")]
    [InlineData("?!")]
    [InlineData("SELECT * FROM dbo.Orders")]
    [InlineData("```\nwhat is the value of this\n```")]
    [InlineData("https://example.org/what-is-the-value")]
    [InlineData("\uD800")]
    public async Task A_question_without_a_clear_language_is_answered(string question) =>
        Assert.Contains(Automatic, await SystemAsync(Model(Other), new ChatTurnRequest(question)), StringComparison.Ordinal);

    [Fact]
    public async Task Close_languages_are_not_refused_for_each_other()
    {
        await SystemAsync(Model("sr"), new ChatTurnRequest("Koja je razlika između ta dva izvještaja?"));
        await SystemAsync(Model("ms"), new ChatTurnRequest("Apa perbedaan antara kedua laporan ini?"));
        await SystemAsync(Model("nb"), new ChatTurnRequest("Hva er forskjellen mellom de to rapportene?"));
        await SystemAsync(Model("ja"), new ChatTurnRequest("東京都人口"));
    }

    [Fact]
    public async Task A_question_about_a_pasted_text_counts_by_its_own_language()
    {
        var pasted = string.Join(' ', Enumerable.Repeat("This is the text of the report that we have to read.", 50));
        await SystemAsync(Model("de"), new ChatTurnRequest("Fasse mir bitte den folgenden Text zusammen:\n\n" + pasted));
        await SystemAsync(Model("de"), new ChatTurnRequest(pasted + "\n\nWas ist der Inhalt?"));
        await RefusedAsync("en", Model("fr"), new ChatTurnRequest("Fasse mir bitte den folgenden Text zusammen:\n\n" + pasted));
    }

    [Theory]
    [InlineData("What is the capital of France?")]
    [InlineData("Was ist die Hauptstadt von Frankreich?")]
    [InlineData("ما هي عاصمة فرنسا؟")]
    [InlineData("フランスの首都はどこですか？")]
    [InlineData("OK")]
    public async Task A_fixed_language_wins_over_every_question(string question)
    {
        // The language of the question need not be supported.
        foreach (var fixedLanguage in new[] { "de", "DE", "German" })
        {
            var ofOptions = Model("de", "it");
            await new ChatOrchestrator(ofOptions, new ChatOptions { ReplyLanguage = fixedLanguage }).AskAsync(new ChatTurnRequest(question));
            var ofTurn = await SystemAsync(Model("de", "it"), new ChatTurnRequest(question) { ReplyLanguage = fixedLanguage });
            Assert.Contains("- Write the whole answer in German.\n", ofTurn, StringComparison.Ordinal);
            Assert.DoesNotContain(Automatic, ofTurn, StringComparison.Ordinal);
            Assert.Equal(ofTurn, ofOptions.Requests[0].Messages[0].Content);
        }
    }

    [Fact]
    public async Task A_fixed_language_the_model_does_not_support_is_refused_before_the_search()
    {
        var (model, retriever) = (Model("de", "ar"), new FixedRetriever("text"));
        var chat = new ChatOrchestrator(model, new ChatOptions { Retriever = retriever, ReplyLanguage = "French" });
        // The question is in a supported language: the fixed one counts.
        var request = new ChatTurnRequest("Was ist die Hauptstadt von Frankreich?") { Search = Chat.Scope };
        AssertUnsupported("fr", await Assert.ThrowsAsync<ChatFailureException>(() => chat.AskAsync(request)));
        AssertUnsupported("fr", await Assert.ThrowsAsync<ChatFailureException>(
            () => chat.MeasurePromptAsync(request, TestContext.Current.CancellationToken)));
        AssertUnsupported("es-419", await Assert.ThrowsAsync<ChatFailureException>(() => chat.AskAsync(request with { ReplyLanguage = "es-419" })));
        AssertUnsupported("Klingon", await Assert.ThrowsAsync<ChatFailureException>(() => chat.AskAsync(request with { ReplyLanguage = "Klingon" })));
        Assert.Empty(model.Requests);
        Assert.Empty(retriever.Searched);

        await chat.AskAsync(request with { ReplyLanguage = "ar" });
        Assert.Contains("- Write the whole answer in Arabic.\n", model.Requests[0].Messages[0].Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_model_without_a_list_accepts_every_language()
    {
        var model = ScriptedChatModel.Says("ok");
        Assert.Null(model.Info.SupportedReplyLanguages);
        foreach (var (language, name) in new[]
        {
            ("de", "German"), ("ar", "Arabic"), ("tlh", "tlh"), ("Klingon", "Klingon"), ("pt-BR", "Portuguese (Brazil)"), ("de-AT", "German (de-AT)"),
            ("es-419", "Spanish (es-419)"), ("zh-Hant", "Chinese (Traditional)"), ("Lao", "Lao"), ("German (Austria)", "German (Austria)"),
        })
        {
            Assert.True(model.Info.SupportsReplyLanguage(language));
            Assert.Contains($"- Write the whole answer in {name}.\n",
                await SystemAsync(ScriptedChatModel.Says("ok"), new ChatTurnRequest("q") { ReplyLanguage = language }), StringComparison.Ordinal);
        }
        Assert.Contains(Automatic, await SystemAsync(model, new ChatTurnRequest("Quelle est la capitale de la France ?")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_empty_list_supports_no_language()
    {
        await RefusedAsync("en", Model(), new ChatTurnRequest("What is the capital of France?"));
        await RefusedAsync("de", Model(), new ChatTurnRequest("OK") { ReplyLanguage = "de" });
    }

    [Theory]
    [InlineData("de", "de-AT", true)]
    [InlineData("de-CH", "de", true)]
    [InlineData("DE", "de", true)]
    [InlineData("de", "German", true)]
    [InlineData("de", "german (austria)", true)]
    [InlineData("pt-BR", "pt", true)]
    [InlineData("pt-BR", "pt-PT", false)]
    [InlineData("pt-BR", "Portuguese (Brazil)", true)]
    [InlineData("pt-BR", "Portuguese (Portugal)", false)]
    [InlineData("zh-Hans", "zh-TW", false)]
    [InlineData("zh-Hant", "zh-TW", true)]
    [InlineData("zh-CN", "Simplified Chinese", true)]
    [InlineData("no", "nb", true)]
    [InlineData("nb", "nn", false)]
    [InlineData("he", "iw", true)]
    [InlineData("fil", "tl", true)]
    [InlineData("fi", "fil", false)]
    [InlineData("zu", "zu-ZA", true)]
    [InlineData("en", "tlh", false)]
    [InlineData("en", "Klingon", false)]
    public void A_model_supports_a_language_with_its_regions(string supported, string language, bool expected) =>
        Assert.Equal(expected, new ChatModelInfo(1000) { SupportedReplyLanguages = [supported] }.SupportsReplyLanguage(language));

    [Fact]
    public async Task A_very_long_question_is_recognised_quickly()
    {
        var text = string.Concat(Enumerable.Repeat("`x ```a.b://", 200_000));
        var started = System.Diagnostics.Stopwatch.StartNew();
        await Assert.ThrowsAsync<ChatFailureException>(() => new ChatOrchestrator(Model(Other)).AskAsync(new ChatTurnRequest(text + "\nWas ist das für ein Text?")));
        Assert.InRange(started.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(10));
    }

    private static ScriptedChatModel Model(params string[] languages) =>
        new(_ => [new ChatModelText("ok")]) { Info = new ChatModelInfo(8000) { SupportedReplyLanguages = languages } };

    /// <summary>The system message of a turn that is answered.</summary>
    private static async Task<string> SystemAsync(ScriptedChatModel model, ChatTurnRequest request)
    {
        await new ChatOrchestrator(model).AskAsync(request);
        return model.Requests[^1].Messages[0].Content;
    }

    private static async Task RefusedAsync(string language, ScriptedChatModel model, ChatTurnRequest request) =>
        AssertUnsupported(language, await Assert.ThrowsAsync<ChatFailureException>(() => new ChatOrchestrator(model).AskAsync(request)));

    private static void AssertUnsupported(string language, ChatFailureException failure)
    {
        Assert.Equal((EngineMessageCodes.ChatLanguageUnsupported, language), (failure.ErrorCode, failure.EngineMessage.Args["Language"]));
        Assert.Equal($"The chat model does not support the language {language}.", failure.Message);
    }
}
