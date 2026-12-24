// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Chat;

/// <summary>What tells the languages of one script apart: frequent short words, words that begin a question, and letters.</summary>
/// <param name="Tag">The language.</param>
/// <param name="Words">Its words in lower case, separated by spaces.</param>
/// <param name="Letters">Letters it uses and others of the script do not.</param>
internal sealed record LanguageProfile(string Tag, string Words, string Letters)
{
    /// <summary>The Latin script.</summary>
    public static readonly LanguageProfile[] Latin =
    [
        new("en", "the and is are was were what which who whose how why when where does did do can could should would will of to in on for with from by an a it this that these those there have has not you your my we our they please explain show tell list find give write translate summarize summarise hello thanks about between if or be i me many much mean means need want make get use any all more most into than some work works stand stands both compare latest last first second two three no yes only new every each other he she his her its been", ""),
        new("de", "der die das und ist sind war wie was wer wo warum wann welche welcher welches wieso ein eine einen einem einer nicht mit für fuer auf von vom zu zum zur im in den dem des ich du er sie es wir ihr kann kannst können koennen gibt bitte erkläre erklaere zeige schreibe übersetze uebersetze fasse mir mich hat haben werden wird auch oder aber aus bei nach über ueber wenn dass hallo danke viele viel mein meine macht machen bedeutet heißt heisst funktioniert zwischen welchen welchem beide beiden zwei drei vergleiche zusammenfassen letzte letzten kein keine steht stehen neue neuen alle alles noch nur diese dieser dieses unser unsere mehr", "äöüß"),
        new("fr", "le la les un une des du de et est sont était que qui quoi quel quelle quels quelles comment pourquoi quand où ou combien ce cette ces il elle nous vous je tu on ne pas plus dans sur pour par avec sans au aux en se sa son mon ma mes peux peut pouvez faire fait qu explique expliquez montre traduis résume bonjour merci moi signifie fonctionne entre y a l d c n s j deux trois donne donnez compare résumer dernier dernière tous toutes leur leurs ils elles aussi notre nos votre vos cet", "àâæçéèêëîïôœùûüÿ"),
        new("es", "el la los las un una unos unas de del y es son era que qué quien quién cual cuál cuáles como cómo por para porque cuando cuándo donde dónde cuanto cuántos cuántas este esta estos hay no se su sus mi tu yo me con sin en al lo más muy puede puedo puedes explica muestra escribe traduce resume hola gracias está están ser tiene hace significa funciona entre dame dos tres compara resumir todos todas también nuestro nuestra sobre esa ese esos hacer cada último última", "áéíñóúü"),
        new("pt", "o a os as um uma de do da dos das no na nos nas e é são era que quem qual quais como por para porque quando onde quanto quantos quantas este esta isso não se seu sua meu minha eu você com sem em ao à mais muito pode posso podes explique mostre escreva traduza resuma olá obrigado obrigada está estão ser tem há foi faz significa funciona entre dois duas três compara compare resumir todos todas também nosso nossa sobre essa esse fazer cada pelo pela último última existe", "áâãàçéêíóôõú"),
        new("it", "il lo la i gli le un uno una di del della dello dei delle da dal in nel nella e è sono era che chi cosa quale quali come perché perche quando dove quanto quanti quante questo questa questi non si suo sua mio mia io tu con senza su per al alla più molto può posso puoi spiega spiegami mostra scrivi traduci riassumi ciao grazie ho ha fa significa funziona tra fra c l due tre dammi confronta riassumere tutti tutte anche nostro nostra ultimo ultima ogni fare dai dalla nelle sulla degli ci", "àèéìòù"),
        new("nl", "de het een en is zijn was waren wat welke wie waar waarom wanneer hoe hoeveel niet met voor van op in aan te naar uit bij om door over ik jij je u hij zij we wij kan kun kunt kunnen heeft hebben wordt worden ook of maar als dat dit deze die mij mijn leg uitleg schrijf vertaal vat hallo bedankt dank er veel geef toon doet betekent werkt tussen twee drie beide alle geen nog onze maak vergelijk laatste", "ëï"),
        new("sv", "och är var det den en ett att som vad vem vilken vilket vilka hur varför när med för på av till från inte om kan jag du han hon vi ni de har hade ska skulle vill eller men i finns många mycket min mitt förklara visa skriv översätt sammanfatta hej tack så detta", "åäö"),
        new("da", "og er var det den en et at som hvad hvem hvilken hvilket hvilke hvordan hvorfor hvornår hvor med for på af til fra ikke om kan jeg du han hun vi i de har havde skal skulle vil eller men findes mange meget min mit forklar vis skriv oversæt opsummer hej tak denne dette blev nogle", "åæø"),
        new("no", "og er var det den en et å at som hva hvem hvilken hvilket hvilke hvordan hvorfor når hvor med for på av til fra ikke om kan jeg du han hun vi dere de har hadde skal skulle vil eller men finnes mange mye min mitt forklar vis skriv oversett oppsummer hei takk denne dette ble noen", "åæø"),
        new("fi", "ja on ovat oli mikä mitä kuka missä mistä mihin miksi milloin koska kuinka miten montako paljonko ei en et se ne tämä tämän että joka mutta tai kun kuin minä sinä hän me te he voi voin voiko voit minun olen olla kanssa selitä näytä kirjoita käännä hei moi kiitos suomen", "äö"),
        new("is", "og er var það þetta sem hvað hver hvaða hvernig hvers vegna hvenær hvar með fyrir á af til frá ekki um get ég þú hann hún við þið þeir hefur hafa eða en að í útskýrðu sýndu skrifaðu halló takk mikið margir", "áðéíóúýþæö"),
        new("pl", "i w z na do od o że się jest są był była co kto jak jaki jaka jakie jakiego który która które dlaczego czemu kiedy gdzie ile czy nie to ten ta te dla przez po za ja ty on my wy mogę może możesz mam ma jego oraz lub ale wyjaśnij pokaż napisz przetłumacz streść cześć dziękuję dzięki proszę mi", "ąćęłńóśźż"),
        new("cs", "a v z na do od o že se je jsou byl byla co kdo jak jaký jaká jaké který která které proč kdy kde kolik ne není to ten ta pro při po za já ty on my vy mohu může můžeš mám má jeho nebo ale vysvětli ukaž napiš přelož shrň ahoj děkuji prosím mi s k jsem", "áčďéěíňóřšťúůýž"),
        new("sk", "a v z na do od o že sa je sú bol bola čo kto ako aký aká aké ktorý ktorá ktoré prečo kedy kde koľko nie to ten tá pre pri po za ja ty on my vy môžem môže môžeš mám má jeho alebo ale vysvetli ukáž napíš prelož zhrň ahoj ďakujem prosím mi s k som", "áäčďéíĺľňóôŕšťúýž"),
        new("sl", "in v z na do od o da se je so bil bila kaj kdo kako kakšen kakšna kakšno kateri katera katero zakaj kdaj kje koliko ne ni to ta za pri po jaz ti on mi vi lahko moram ima njegov ali ampak pa razloži pokaži napiši prevedi povzemi živjo hvala prosim s k sem", "čšž"),
        new("hr", "i u s na do od o da se je su bio bila što šta tko ko kako kakav kakva kakvo koji koja koje zašto kada gdje gde koliko ne nije to taj ta za pri po ja ti on mi vi mogu može možeš imam ima njegov ili ali a objasni pokaži napiši prevedi sažmi bok zdravo hvala molim sam li iz", "čćđšž"),
        new("hu", "a az és van vannak volt mi mit ki hogyan hogy miért mikor hol hány mennyi melyik milyen nem egy ez ezt ezek is meg de vagy ha én te ő ti ők lehet tudom kell nekem magyarázd mutasd írd fordítsd foglald szia köszönöm kérem mennyibe között csak", "áéíóöőúüű"),
        new("ro", "și si este sunt era ce cine care cum de pentru când cand unde cât cat câți câte un o în in la cu din pe nu se al ai ale acest această aceste eu tu el ea noi voi pot poate poți am are sau dar explică arată scrie tradu rezumă salut bună mulțumesc multumesc să mai fi", "ăâîșşțţ"),
        new("sq", "dhe është janë ishte çfarë cfare kush si pse kur ku sa cili cila në nga me për të një i e nuk ky kjo këto unë ti ai ajo ne ju mund kam ka ose por që shpjego trego shkruaj përkthe përshëndetje faleminderit më shumë", "çë"),
        new("tr", "ve bir bu şu o ne nedir nasıl nasil neden niçin niye kim hangi nerede nereye kaç mi mı mu mü değil için icin ile de da çok daha en gibi ben sen biz siz var yok olarak olan ama veya açıkla göster yaz çevir özetle merhaba teşekkürler lütfen bana kadar arasındaki midir son iki üç bütün tüm bunu hangileri her sonra önce söyle", "çğıöşüİ"),
        new("az", "və bir bu o nə nədir necə niyə kim hansı harada haraya neçə mi deyil üçün ilə də da çox daha ən kimi mən sən biz siz var yox olaraq olan amma izah göstər yaz tərcümə salam təşəkkür zəhmət mənə arasında edir", "çəğıöşüİ"),
        new("et", "ja on oli mis mida kes kus kuhu miks millal kuidas kui palju mitu milline ei see selle need et aga või kas ma sa ta me te nad võin võib minu olen olla koos selgita näita kirjuta tõlgi tere aitäh palun eesti", "äõöüšž"),
        new("lv", "un ir bija kas ko kurš kura kāds kāda kāpēc kad kur kā cik nav šis šī tas tā ar par no uz pie es tu viņš viņa mēs jūs var varu man vai bet ka paskaidro parādi uzraksti pārtulko sveiki paldies lūdzu starp", "āčēģīķļņšūž"),
        new("lt", "ir yra buvo kas ką kuris kuri koks kokia kodėl kada kur kaip kiek ne nėra šis ši tas ta su apie iš į prie aš tu jis ji mes jūs gali galiu man ar bet kad paaiškink parodyk parašyk išversk labas ačiū prašau tarp", "ąčęėįšųūž"),
        new("id", "yang dan di ke dari ini itu adalah apa siapa bagaimana mengapa kenapa kapan mana dimana berapa tidak bukan untuk dengan pada saya anda kamu dia kami kita mereka bisa dapat akan sudah atau tetapi jika jelaskan tunjukkan tulis terjemahkan ringkas halo terima kasih tolong boleh ialah antara ada", ""),
        new("vi", "và là của có không gì ai nào như thế tại sao vì khi đâu ở bao nhiêu cho với trong từ đến này đó tôi bạn anh chị chúng được một những các hoặc nhưng nếu hãy giải thích viết dịch tóm tắt xin chào cảm ơn về làm giữa", "ăđơưạảấầẩẫậắằẳẵặẹẻẽếềểễệỉĩịọỏốồổỗộớờởỡợụủũứừửữựỳỵỷỹ"),
        new("ca", "el la els les un una uns de del dels i és són era que què qui quin quina quins quines com per a perquè quan on quant quants aquest aquesta no es seu seva meu jo tu amb sense en al més molt pot puc pots explica mostra escriu tradueix resumeix hola gràcies hi ha està", "àçèéíïòóúü"),
        new("gl", "o a os as un unha de do da dos das no na e é son era que quen cal cales como por para porque cando onde canto cantos este esta isto non se seu súa meu miña eu ti vostede con sen en ao á máis moi pode podo podes explica mostra escribe traduce resume ola grazas está hai", "áéíñóú"),
        new("eu", "eta da dira zen zer nor zein nola zergatik noiz non zenbat ez bat hau hori hura ni zu bera gu dut du dago daude dezaket daiteke edo baina ere azaldu erakutsi idatzi itzuli kaixo eskerrik asko mesedez arteko", ""),
        new("ga", "agus is tá bhí cad céard cé conas cén fáth cathain cá áit mé tú sé sí muid sibh siad an na ar le do go i níl ní nach seo sin leis ach nó mínigh scríobh aistrigh dia duit raibh maith agat bhfuil", "áéíóú"),
        new("cy", "a ac y yr yn mae oedd beth pwy sut pam pryd ble faint nid ddim i o ar gan gyda am fi ti ef hi ni chi nhw gallaf gallwch rydw neu ond os esboniwch dangoswch ysgrifennwch cyfieithwch helo diolch hwn hon yw ydy", "ŵŷ"),
        new("mt", "u hu hija huma kien x xinhu inhu min kif għaliex għala meta fejn kemm liema ma mhux dan din dawn jien int aħna intom ta tal il li fi għal bejn jew imma jekk spjega bonġu grazzi jista nista", "ċġħż"),
        new("af", "die en is was wat wie waar hoekom waarom wanneer hoe hoeveel nie met vir van op in aan na uit by om deur ek jy hy sy ons julle kan het word ook of maar as dat dit hierdie my verduidelik wys skryf vertaal hallo dankie baie asseblief tussen", ""),
        new("sw", "na ya wa kwa ni katika nini nani jinsi gani vipi kwanini lini wapi ngapi si hii hiyo huu hizi mimi wewe yeye sisi ninyi wao naweza unaweza inaweza kuwa au lakini kama eleza onyesha andika tafsiri habari asante tafadhali kati za la cha", ""),
        new("fil", "ang ng mga sa ay ano sino paano bakit kailan saan nasaan ilan alin hindi ito iyan iyon ako ikaw siya kami tayo sila pwede maaari may mayroon o pero kung para ipaliwanag ipakita isulat isalin kumusta salamat po ko mo at", ""),
    ];

    /// <summary>The Cyrillic script. Russian is the most frequent one, so it comes first.</summary>
    public static readonly LanguageProfile[] Cyrillic =
    [
        new("ru", "и в на с что это как кто где когда почему какой какая какие какое сколько не для из по от до к у о я ты он она мы вы они есть быть был была можно могу может или но если объясни покажи напиши переведи привет спасибо пожалуйста мне между чем", "ыэёъ"),
        new("uk", "і в у на з що це як хто де коли чому який яка які яке скільки не для із по від до я ти він вона ми ви вони є бути був була можна можу може або але якщо поясни покажи напиши переклади привіт дякую ласка мені між та чи", "іїєґ"),
        new("be", "і ў у на з што гэта як хто дзе калі чаму які якая якія якое колькі не для па ад да я ты ён яна мы вы яны ёсць быць быў была можна магу можа або але растлумач пакажы напішы перакладзі прывітанне дзякуй ласка мне паміж", "іўыэё"),
        new("bg", "и в на с какво какъв каква какви кой коя кое как къде кога защо колко не за от по до аз ти той тя ние вие те е са беше може мога или но ако обясни покажи напиши преведи здравей благодаря моля ми между това този тази се да ли със", "ъ"),
        new("sr", "и у на с са шта што како ко где када зашто који која које колико не није за од по до ја ти он она ми ви они је су био била може могу или али ако објасни покажи напиши преведи здраво хвала молим између ово овај се да ли", "ђћљњџј"),
        new("mk", "и во на со што како кој која кое каде кога зошто колку не за од по до јас ти тој таа ние вие тие е се беше може можам или но ако објасни покажи напиши преведи здраво благодарам молам меѓу ова овој да ли", "ѓќѕљњџј"),
        new("kk", "және мен бұл не қалай кім қайда қашан неге қандай қанша емес үшін бар жоқ бір деген болып немесе бірақ егер сен ол біз сіз олар түсіндір көрсет жаз аудар сәлем рахмет маған арасындағы қай", "әғқңөұүһіы"),
        new("ky", "жана менен бул эмне кандай ким кайда качан үчүн канча эмес бар жок бир болуп же бирок эгер мен сен ал биз сиз алар түшүндүр көрсөт жаз котор салам рахмат мага ортосундагы кайсы", "ңөүыэ"),
        new("mn", "ба бол энэ юу яаж хэн хаана хэзээ яагаад ямар хэдэн биш байна юм нь би чи тэр бид та тэд эсвэл гэхдээ хэрэв тайлбарла харуул бич орчуул сайн уу баярлалаа надад хооронд вэ", "өүэ"),
        new("tg", "ва ин чӣ чист чи хел чаро кай куҷо кӣ кадом чанд не нест барои аз дар ба бо ман ту ӯ мо шумо онҳо аст ҳаст ё аммо агар фаҳмон нишон навис тарҷума салом раҳмат лутфан байни", "ӣӯҷҳқғ"),
    ];

    /// <summary>The Arabic script. Arabic is the most frequent one, so it comes first.</summary>
    public static readonly LanguageProfile[] Arabic =
    [
        new("ar", "في من ما ماذا هو هي هل كيف لماذا متى أين اين كم أي اي على الى إلى عن مع هذا هذه ذلك التي الذي أن ان إن لا لم ليس كان كانت يكون أنا انا أنت نحن هم أو او ثم بين كل بعد قبل يمكن يمكنني اشرح أشرح اكتب ترجم لخص أعطني اعطني مرحبا شكرا لي عند قد لكن إذا اذا", "ةىيكإأؤ"),
        new("fa", "در از به با که این آن را است هست چه چیست چی چگونه چطور چرا کی کجا چند کدام نه نیست برای و یا اما اگر من تو او ما شما آنها می شود شد کرد کنید کن باشد بود توضیح نشان بنویس ترجمه خلاصه سلام ممنون لطفا بین هر های ها کنم", "پچژگکی"),
        new("ur", "ہے ہیں تھا تھی میں کا کی کے کو سے پر اور یہ وہ کیا کیسے کون کہاں کب کیوں کتنے کتنا کتنی کس نہیں لیے ساتھ یا لیکن اگر ہم آپ تم مجھے سکتا سکتے سکتی کریں کرو بتائیں وضاحت لکھیں ترجمہ خلاصہ سلام شکریہ درمیان ایک", "ٹڈڑںےہھپچژگکی"),
        new("ps", "په د چې دا دی ده دي څه څنګه څوک چیرته کله ولې څومره کوم نه نشته لپاره له سره او یا خو که زه ته هغه موږ تاسو دوی کې کړئ کړه ولیکه وژباړه سلام مننه مهرباني ترمنځ یو", "ټډړښځڅېۍګڼي"),
        new("ckb", "لە بە بۆ و کە ئەم ئەو چی چییە چۆن کێ کوێ کەی بۆچی چەند کام نییە نا یان بەڵام ئەگەر من تۆ ئێمە ئێوە ئەوان هەیە دەکات بکە بنووسە وەرگێڕە سڵاو سوپاس تکایە نێوان", "ۆێڕڵەۊ"),
        new("ug", "ۋە بۇ شۇ نېمە قانداق كىم نەدە قاچان نېمىشقا قانچە ئەمەس بار يوق ئۈچۈن بىلەن مەن سەن ئۇ بىز سىز ياكى لېكىن ئەگەر سالام رەھمەت", "ۇۆۈۋېەڭيك"),
        new("sd", "۾ جو جي جا کي کان ۽ هي اهو ڇا ڪيئن ڪير ڪٿي ڪڏهن ڇو ڪيترا نه آهي آهن لاءِ سان يا پر جيڪڏهن مان توهان اسان", "ڪڻٻڄڃڇڏڌڊڍٽٿڦڙي"),
    ];

    /// <summary>The Devanagari script. Hindi is the most frequent one, so it comes first.</summary>
    public static readonly LanguageProfile[] Devanagari =
    [
        new("hi", "है हैं था थी में का की के को से पर और यह वह क्या कैसे कौन कहाँ कहां कब क्यों कितने कितना कितनी किस नहीं लिए साथ या लेकिन अगर मैं हम आप तुम मुझे सकता सकते सकती करें करो बताइए समझाएं लिखें अनुवाद नमस्ते धन्यवाद बीच एक ने", ""),
        new("mr", "आहे आहेत होता होती मध्ये चा ची चे ला आणि हे तो ती काय कसे कसा कोण कुठे कधी का किती कोणते नाही साठी सह किंवा पण जर मी आम्ही तुम्ही मला शकतो शकता करा सांगा समजावून लिहा भाषांतर नमस्कार धन्यवाद एक", "ळ"),
        new("ne", "छ छन थियो मा को का की ले लाई बाट र यो त्यो के कसरी कहाँ कहिले किन कति कुन छैन होइन लागि सँग वा तर यदि म हामी तपाईं तिमी मलाई सक्छ सक्छु गर्नुहोस् बताउनुहोस् लेख्नुहोस् अनुवाद नमस्ते धन्यवाद बीच एक हो गर्ने", ""),
    ];

    /// <summary>The Hebrew script. Hebrew is the most frequent one, so it comes first.</summary>
    public static readonly LanguageProfile[] Hebrew =
    [
        new("he", "של את על הוא היא מה מי איך למה מדוע מתי איפה היכן כמה איזה איזו לא כן עם או אבל אם אני אתה אנחנו הם זה זאת יש אין אל בין כל תסביר הסבר כתוב תרגם שלום תודה בבקשה לי", ""),
        new("yi", "איז זענען דער די דאָס און וואָס ווער ווי וואו ווען פארוואס פאַרוואָס וויפל נישט ניט מיט פאר פֿאַר אויף פון פֿון איך דו ער זי מיר איר זיי קען אדער אָדער אבער אָבער אויב ביטע דאַנק צווישן", "װױײ"),
    ];
}
