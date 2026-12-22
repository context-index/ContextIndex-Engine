// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
using System.Globalization;
using System.Text;

namespace ContextIndex.Engine.Benchmarks;

/// <summary>A question and the keys of the documents that answer it.</summary>
internal sealed record QualityQuery(string Language, string Text, IReadOnlyList<string> Right);

/// <summary>Documents that are searched together, and the questions asked about them.</summary>
internal sealed record QualitySet(string Name, IReadOnlyDictionary<string, string> Documents, IReadOnlyList<QualityQuery> Queries);

/// <summary>Invented texts for <see cref="SearchQuality"/>: the same facts in four languages, and filler of common words.</summary>
internal static class SearchQualityCorpus
{
    public static readonly string[] Languages = ["en", "de", "tr", "ar"];

    /// <summary>One fact: heading, passage, a question in other words and a short query, in the order of <see cref="Languages"/>.</summary>
    private sealed record Topic(string Name, (string Heading, string Passage, string Question, string Short)[] Texts);

    private static readonly Topic[] Topics =
    [
        new("glacier",
        [
            ("Ice", "A glacier is a slow river of ice. Its weight grinds the rock below and leaves a wide valley behind.", "what carved the valley in the mountains", "ice that moves over the rock"),
            ("Eis", "Ein Gletscher ist ein langsamer Strom aus Eis. Sein Gewicht schleift den Fels und hinterlässt ein breites Tal.", "wodurch ist das Tal in den Bergen entstanden", "Eis, das sich über den Fels bewegt"),
            ("Buz", "Buzul, yavaş akan bir buz nehridir. Ağırlığı alttaki kayayı aşındırır ve geride geniş bir vadi bırakır.", "dağlardaki vadiyi ne oluşturdu", "kayanın üzerinde ilerleyen buz"),
            ("الجليد", "النهر الجليدي كتلة من الجليد تتحرك ببطء، ويحفر وزنها الصخر تحتها ويترك وراءه واديا واسعا.", "ما الذي حفر الوادي في الجبال", "جليد يتحرك فوق الصخر"),
        ]),
        new("compass",
        [
            ("Navigation", "The needle of a compass is a small magnet. It turns until it points north, so sailors kept their course without stars.", "how did sailors find the way at sea", "the instrument that shows north"),
            ("Navigation", "Die Nadel im Kompass ist ein kleiner Magnet. Sie dreht sich nach Norden, und Seeleute hielten damit ohne Sterne ihren Kurs.", "wie fanden Seeleute auf dem Meer den Weg", "das Gerät, das nach Norden zeigt"),
            ("Yön bulma", "Pusulanın iğnesi küçük bir mıknatıstır. Kuzeyi gösterene kadar döner; denizciler yıldızlar olmadan da rotalarını korurdu.", "denizciler denizde yolu nasıl buluyordu", "kuzeyi gösteren alet"),
            ("الملاحة", "إبرة البوصلة مغناطيس صغير يدور حتى يشير إلى الشمال، وبها حافظ البحارة على مسارهم من دون نجوم.", "كيف عرف البحارة الطريق في البحر", "الأداة التي تشير إلى الشمال"),
        ]),
        new("bees",
        [
            ("Orchard", "Bees carry pollen from blossom to blossom. Without their visits most apple trees would bear no fruit.", "why does a fruit farmer need insects", "insects and the harvest of apples"),
            ("Obstgarten", "Bienen tragen den Pollen von Blüte zu Blüte. Ohne ihren Besuch trügen die meisten Apfelbäume keine Früchte.", "warum braucht ein Obstbauer Insekten", "Insekten und die Ernte der Äpfel"),
            ("Meyve bahçesi", "Arılar çiçekten çiçeğe polen taşır. Onların ziyareti olmasa çoğu elma ağacı meyve vermezdi.", "meyve yetiştiren çiftçinin neden böceklere ihtiyacı var", "böcekler ve elma hasadı"),
            ("البستان", "ينقل النحل حبوب اللقاح من زهرة إلى زهرة، ولولا زياراته لما أثمرت معظم أشجار التفاح.", "لماذا يحتاج مزارع الفاكهة إلى الحشرات", "الحشرات وحصاد التفاح"),
        ]),
        new("vaccine",
        [
            ("Protection", "A vaccine shows the immune system a harmless part of a germ. The body remembers it and defends itself faster later.", "how can the body learn to fight an illness before it comes", "an injection against disease"),
            ("Schutz", "Ein Impfstoff zeigt dem Immunsystem einen harmlosen Teil eines Erregers. Der Körper merkt ihn sich und wehrt sich später schneller.", "wie lernt der Körper, eine Krankheit abzuwehren, bevor sie kommt", "eine Spritze gegen Krankheit"),
            ("Korunma", "Aşı, bağışıklık sistemine mikrobun zararsız bir parçasını tanıtır. Vücut onu hatırlar ve sonra kendini daha hızlı savunur.", "vücut bir hastalıkla savaşmayı önceden nasıl öğrenir", "hastalığa karşı iğne"),
            ("الوقاية", "يعرض اللقاح على جهاز المناعة جزءا غير ضار من الجرثومة، فيتذكره الجسم ويدافع عن نفسه بسرعة أكبر لاحقا.", "كيف يتعلم الجسم مقاومة المرض قبل أن يأتي", "حقنة ضد المرض"),
        ]),
        new("tides",
        [
            ("Coast", "Twice a day the sea rises and falls on the beach, because the moon pulls the water towards it.", "why does the water go away from the harbour and come back", "the moon and the level of the sea"),
            ("Küste", "Zweimal am Tag steigt und fällt das Meer am Strand, weil der Mond das Wasser zu sich zieht.", "warum geht das Wasser aus dem Hafen und kommt wieder", "der Mond und die Höhe des Meeres"),
            ("Kıyı", "Ay suyu kendine çektiği için deniz kıyıda günde iki kez yükselir ve alçalır.", "limandaki su neden çekilip geri geliyor", "ay ve deniz seviyesi"),
            ("الساحل", "يرتفع البحر وينخفض على الشاطئ مرتين في اليوم لأن القمر يجذب الماء نحوه.", "لماذا يبتعد الماء عن الميناء ثم يعود", "القمر ومستوى البحر"),
        ]),
        new("coffee",
        [
            ("Roasting", "Raw coffee beans are green and taste of grass. Only the heat of the roaster makes them brown and gives the aroma.", "where does the smell of the morning drink come from", "green beans in the heat"),
            ("Rösten", "Rohe Kaffeebohnen sind grün und schmecken nach Gras. Erst die Hitze der Röstmaschine macht sie braun und gibt ihnen das Aroma.", "woher kommt der Duft des Getränks am Morgen", "grüne Bohnen in der Hitze"),
            ("Kavurma", "Çiğ kahve çekirdekleri yeşildir ve ot tadındadır. Onları kahverengi yapan ve aromayı veren kavurma makinesinin ısısıdır.", "sabah içilen içeceğin kokusu nereden gelir", "ısıda yeşil çekirdekler"),
            ("التحميص", "حبوب البن النيئة خضراء وطعمها كالعشب، وحرارة المحمصة وحدها تجعلها بنية وتمنحها الرائحة.", "من أين تأتي رائحة مشروب الصباح", "حبوب خضراء في الحرارة"),
        ]),
        new("lighthouse",
        [
            ("Tower", "The lamp of the lighthouse turns at night and warns ships of the cliffs near the shore.", "what keeps a captain from hitting the coast in the dark", "a light for the ships"),
            ("Turm", "Die Lampe des Leuchtturms dreht sich in der Nacht und warnt Schiffe vor den Klippen am Ufer.", "was bewahrt einen Kapitän im Dunkeln vor der Küste", "ein Licht für die Schiffe"),
            ("Kule", "Deniz fenerinin lambası geceleri döner ve gemileri kıyıdaki kayalıklara karşı uyarır.", "karanlıkta kaptanı kıyıya çarpmaktan ne korur", "gemiler için bir ışık"),
            ("البرج", "يدور مصباح المنارة في الليل ويحذر السفن من الصخور القريبة من الشاطئ.", "ما الذي يحمي القبطان من الاصطدام بالساحل في الظلام", "ضوء للسفن"),
        ]),
        new("paper",
        [
            ("Recycling", "Old newspapers are soaked in water until they fall apart. The fibres are pressed and dried and become new sheets.", "what happens to the magazines that people throw away", "from waste to a new notebook"),
            ("Wiederverwertung", "Alte Zeitungen liegen im Wasser, bis sie zerfallen. Die Fasern werden gepresst und getrocknet und ergeben neue Bogen.", "was geschieht mit den Heften, die Leute wegwerfen", "vom Abfall zum neuen Heft"),
            ("Geri dönüşüm", "Eski gazeteler dağılana kadar suda bekletilir. Lifler preslenip kurutulur ve yeni yapraklar olur.", "insanların attığı dergilere ne olur", "atıktan yeni deftere"),
            ("إعادة التدوير", "تنقع الصحف القديمة في الماء حتى تتفكك، ثم تضغط الألياف وتجفف فتصبح أوراقا جديدة.", "ماذا يحدث للمجلات التي يرميها الناس", "من النفايات إلى دفتر جديد"),
        ]),
        new("volcano",
        [
            ("Eruption", "Melted rock gathers under the mountain. When the pressure is too high, it breaks out as lava and ash covers the fields.", "why did the village have to flee from the mountain", "hot stone from the depth of the earth"),
            ("Ausbruch", "Unter dem Berg sammelt sich geschmolzenes Gestein. Wird der Druck zu hoch, bricht es als Lava aus und Asche bedeckt die Felder.", "warum musste das Dorf vor dem Berg fliehen", "heisser Stein aus der Tiefe der Erde"),
            ("Patlama", "Dağın altında erimiş kaya birikir. Basınç çok yükselince lav olarak dışarı çıkar ve tarlaları kül kaplar.", "köy neden dağdan kaçmak zorunda kaldı", "yerin derinliğinden gelen sıcak taş"),
            ("الثوران", "تتجمع الصخور المنصهرة تحت الجبل، وعندما يرتفع الضغط كثيرا تخرج حمما ويغطي الرماد الحقول.", "لماذا اضطر أهل القرية إلى الهرب من الجبل", "حجر ساخن من أعماق الأرض"),
        ]),
        new("bridge",
        [
            ("Bridges", "Steel grows longer in summer. The gaps at both ends of a bridge leave room for it, so the road does not bend.", "why is there an open joint in the street over the river", "metal and warm weather"),
            ("Brücken", "Stahl wird im Sommer länger. Die Fugen an beiden Enden einer Brücke lassen ihm Platz, damit sich die Strasse nicht verbiegt.", "warum gibt es einen offenen Spalt in der Strasse über dem Fluss", "Metall und warmes Wetter"),
            ("Köprüler", "Çelik yazın uzar. Köprünün iki ucundaki boşluklar ona yer bırakır, böylece yol eğilmez.", "nehrin üzerindeki yolda neden açık bir aralık var", "metal ve sıcak hava"),
            ("الجسور", "يتمدد الفولاذ في الصيف، وتترك الفواصل في طرفي الجسر مكانا له حتى لا ينحني الطريق.", "لماذا يوجد شق مفتوح في الشارع فوق النهر", "المعدن والطقس الحار"),
        ]),
    ];

    /// <summary>The words that most sentences of a language have, and nouns of invented school books.</summary>
    private static readonly Dictionary<string, (string[] Common, string[] Nouns)> Filler = new()
    {
        ["en"] = (["the", "a", "of", "and", "in", "to", "is", "that", "with", "for", "on", "as", "by", "this", "from", "which", "are", "can", "when", "why", "how", "what", "does", "it", "not"],
            ["market", "treaty", "senate", "triangle", "theorem", "verb", "clause", "budget", "voltage", "molecule", "river", "water", "body", "metal", "people", "street", "earth", "height", "island", "guild"]),
        ["de"] = (["der", "die", "das", "und", "in", "zu", "ist", "mit", "für", "auf", "als", "von", "aus", "ein", "eine", "den", "dem", "sich", "nicht", "was", "wie", "warum", "wird", "es", "im"],
            ["Markt", "Vertrag", "Senat", "Dreieck", "Lehrsatz", "Verb", "Satz", "Haushalt", "Spannung", "Molekül", "Fluss", "Wasser", "Körper", "Metall", "Leute", "Strasse", "Erde", "Höhe", "Insel", "Zunft"]),
        ["tr"] = (["bir", "ve", "bu", "da", "de", "ile", "için", "o", "ne", "neden", "nasıl", "çok", "daha", "gibi", "olan", "olarak", "sonra", "kadar", "en", "her", "ama", "var", "ya", "ki", "mi"],
            ["pazar", "antlaşma", "senato", "üçgen", "teorem", "fiil", "cümle", "bütçe", "gerilim", "molekül", "nehir", "su", "vücut", "metal", "insanlar", "yol", "yer", "yükseklik", "ada", "lonca"]),
        ["ar"] = (["في", "من", "إلى", "على", "عن", "أن", "التي", "الذي", "هذا", "هذه", "ما", "ماذا", "كيف", "لماذا", "كان", "حتى", "ثم", "مع", "كل", "قد", "لا", "بين", "بعد", "قبل", "هو"],
            ["السوق", "المعاهدة", "المجلس", "المثلث", "النظرية", "الفعل", "الجملة", "الميزانية", "الجهد", "الجزيء", "النهر", "الماء", "الجسم", "المعدن", "الناس", "الشارع", "الأرض", "الارتفاع", "الجزيرة", "النقابة"]),
    };

    private static readonly string[] Names =
    [
        "Kelvano", "Tirusta", "Morandil", "Pexolan", "Zubrika", "Halvetor", "Corvenna", "Ludamir", "Sarquin", "Bentola", "Fyrolex", "Gandoril",
        "Ostrevin", "Nalbera", "Quivasto", "Wendolar", "Yarmitex", "Dravonel", "Imbrosta", "Jelkavin", "Rospenta", "Umtaril", "Vesklano", "Arbodine",
    ];

    /// <summary>
    /// The set of the report: two facts in four languages, nine queries, English filler. Every query has four right passages.
    /// </summary>
    public static QualitySet Small()
    {
        var documents = new Dictionary<string, string>(StringComparer.Ordinal);
        AddTopics(documents, Topics[..2], Languages);
        AddFiller(documents, "en", 6);
        string[] order = ["en", "en", "de", "tr", "ar"];
        var queries = new List<QualityQuery>();
        for (var i = 0; i < 9; i++)
        {
            var (topic, language) = i < 5 ? (Topics[0], order[i]) : (Topics[1], Languages[i - 5]);
            var (_, _, question, brief) = topic.Texts[Array.IndexOf(Languages, language)];
            queries.Add(new QualityQuery(language, i == 0 ? question : brief, RightOf(topic)));
        }
        return new QualitySet("cross-small", documents, queries);
    }

    /// <summary>Five facts in four languages, asked in every language in two ways, with filler in every language.</summary>
    /// <param name="heldOut">The other five facts: a setting is chosen without them and checked with them.</param>
    public static QualitySet Cross(bool heldOut)
    {
        var topics = heldOut ? Topics[5..] : Topics[..5];
        var documents = new Dictionary<string, string>(StringComparer.Ordinal);
        AddTopics(documents, topics, Languages);
        foreach (var language in Languages)
        {
            AddFiller(documents, language, 3);
        }
        return new QualitySet(
            heldOut ? "cross-held-out" : "cross", documents,
            [.. Languages.SelectMany(language => Questions(topics, language, RightOf))]);
    }

    /// <summary>All facts in one language, asked in the same language: one right passage per query.</summary>
    public static QualitySet Monolingual(string language)
    {
        var documents = new Dictionary<string, string>(StringComparer.Ordinal);
        AddTopics(documents, Topics, [language]);
        AddFiller(documents, language, 6);
        return new QualitySet("mono", documents, [.. Questions(Topics, language, topic => [$"{topic.Name}-{language}.md"])]);
    }

    /// <summary>Data sheets that differ only in a name and numbers, asked by name and by error code: one right passage per query.</summary>
    public static QualitySet Lookup(string language)
    {
        var documents = new Dictionary<string, string>(StringComparer.Ordinal);
        var queries = new List<QualityQuery>();
        for (var i = 0; i < Names.Length; i++)
        {
            var (name, code, months) = (Names[i], Number(311 + i * 17), Number(3 + i % 9));
            var (text, byName, byCode) = language switch
            {
                "en" => ($"# Pump {name}\n\nThe pump {name} is serviced every {months} months. When the display shows error {code}, the filter is blocked and must be cleaned.\n",
                    $"how often is the {name} serviced", $"what do I do when the display of the pump shows {code}"),
                "de" => ($"# Pumpe {name}\n\nDie Pumpe {name} wird alle {months} Monate gewartet. Zeigt die Anzeige den Fehler {code}, ist der Filter verstopft und muss gereinigt werden.\n",
                    $"wie oft wird die {name} gewartet", $"was mache ich, wenn die Anzeige der Pumpe {code} zeigt"),
                "tr" => ($"# Pompa {name}\n\n{name} pompasının bakımı {months} ayda bir yapılır. Ekranda {code} hatası görünürse filtre tıkanmıştır ve temizlenmelidir.\n",
                    $"{name} bakımı ne kadar sürede bir yapılır", $"pompanın ekranında {code} görünürse ne yapmalıyım"),
                _ => ($"# المضخة {name}\n\nتجرى صيانة المضخة {name} كل {months} أشهر. إذا ظهر على الشاشة الخطأ {code} فالمرشح مسدود ويجب تنظيفه.\n",
                    $"كم مرة تجرى صيانة {name}", $"ماذا أفعل إذا ظهر {code} على شاشة المضخة"),
            };
            var key = $"pump{Number(i)}.md";
            documents[key] = text;
            queries.Add(new QualityQuery(language, byName, [key]));
            queries.Add(new QualityQuery(language, byCode, [key]));
        }
        AddFiller(documents, language, 3);
        return new QualitySet("lookup", documents, queries);
    }

    private static IEnumerable<QualityQuery> Questions(Topic[] topics, string language, Func<Topic, IReadOnlyList<string>> right) =>
        from topic in topics
        let text = topic.Texts[Array.IndexOf(Languages, language)]
        from query in new[] { text.Question, text.Short }
        select new QualityQuery(language, query, right(topic));

    private static string[] RightOf(Topic topic) => [.. Languages.Select(language => $"{topic.Name}-{language}.md")];

    private static void AddTopics(Dictionary<string, string> documents, Topic[] topics, string[] languages)
    {
        foreach (var topic in topics)
        {
            foreach (var language in languages)
            {
                var (heading, passage, _, _) = topic.Texts[Array.IndexOf(Languages, language)];
                documents[$"{topic.Name}-{language}.md"] = $"# {heading}\n\n{passage}\n";
            }
        }
    }

    /// <summary>Books of six sections whose sentences are mostly the common words of the language.</summary>
    private static void AddFiller(Dictionary<string, string> documents, string language, int books)
    {
        var random = new Random(4711 + Array.IndexOf(Languages, language));
        var (common, nouns) = Filler[language];
        string Pick(string[] words) => words[random.Next(words.Length)];
        for (var book = 0; book < books; book++)
        {
            var text = new StringBuilder($"# {Pick(nouns)} {Number(book + 1)}\n\n");
            for (var section = 0; section < 6; section++)
            {
                text.Append($"## {Pick(nouns)} {Pick(nouns)}\n\n");
                for (var sentence = 0; sentence < 9; sentence++)
                {
                    text.AppendJoin(' ', Enumerable.Range(0, random.Next(9, 16)).Select(_ => Pick(random.NextDouble() < 0.4 ? nouns : common))).Append(". ");
                }
                text.Append("\n\n");
            }
            documents[$"filler-{language}-{Number(book)}.md"] = text.ToString();
        }
    }

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);
}
