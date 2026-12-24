<!-- Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# Reply language of the chat

Status: decided on 2026-12-24 and implemented with this page. No open question.

Every application with a chat on the engine needs the same three things: an answer in the language of the question, one fixed language when the
user wants it, and a clear signal when the model cannot do it. They belong into `ContextIndex.Engine.Chat`, so that no application writes them again.

## Goals

1. **Automatic** (the default): each message is answered in the language it is written in.
2. **Fixed**: one language for every answer, whatever the language of the question.
3. **The choice depends on the model**: a model says which reply languages it supports, and the application builds its list from that.
4. **No silent wrong language**: a language the model does not support ends the turn with a code of its own, before the search and the model.
5. Additions only. Without a list of languages, a turn is byte for byte the one of before.

## Non-goals

- Remembering a choice per conversation, greying it out, falling back to automatic, suggesting another model: the application does that with
  the list and the code.
- Checking the language of the answer. The engine asks the model for a language; it does not translate and does not read the answer.
- Translated messages. The engine reports codes, the application has the texts.

## What existed before

| Need | Before | Missing |
|---|---|---|
| Language of the question | a rule in the prompt, `ChatPromptProfile.QuestionLanguageRule` | nothing for a model that knows every language |
| One fixed language | `ChatOptions.ReplyLanguage`, and `ChatTurnRequest.ReplyLanguage` for one turn; an English name such as `German` | language tags |
| Languages of a model | none | the list, in the catalog and at the open model |
| Not supported | none; the model answered in some language | the code |
| Recognising a language | none. `DocumentChunk.Language` and `KeywordQuery` take a tag from the application, and the PostgreSQL store never guesses one | recognition |

## API

```csharp
// ContextIndex.Engine.Abstractions
public const string ChatLanguageUnsupported = "ChatLanguageUnsupported";     // {Language}

// ContextIndex.Engine.Chat
public sealed record ChatModelInfo
{
    public IReadOnlyList<string>? SupportedReplyLanguages { get; init; }     // BCP-47 tags; null: no list, every language is accepted
    public bool SupportsReplyLanguage(string language);                      // a tag or an English name
}
// ChatOptions.ReplyLanguage and ChatTurnRequest.ReplyLanguage: unchanged signature, a tag is accepted besides the English name

// ContextIndex.Engine.Models
public sealed record ChatModelFacts
{
    public IReadOnlyList<string>? SupportedReplyLanguages { get; init; }     // "supportedReplyLanguages" in the JSON of a manifest
}

// ContextIndex.Engine.Chat.LlamaCpp and ContextIndex.Engine.Chat.OpenAICompatible
public sealed record LlamaCppModelOptions { public IReadOnlyList<string>? SupportedReplyLanguages { get; init; } }
public abstract record ChatServerOptions  { public IReadOnlyList<string>? SupportedReplyLanguages { get; init; } }
```

| `SupportedReplyLanguages` | Automatic | Fixed language |
|---|---|---|
| null | the rule in the prompt, as before; nothing is recognised | accepted |
| a list | the language of the question must be in it; one that cannot be recognised is accepted | must be in it |
| an empty list | as a list: every recognised language is refused | refused |

A refused turn throws `ChatFailureException` with `ChatLanguageUnsupported` and the argument `Language`: the tag, or the name that was asked for when the
engine knows no tag for it. `MeasurePromptAsync` does the same.

## Decisions

| # | Question | Decision | Reason |
|---|---|---|---|
| RL1 | A new option, or the existing one | The existing `ReplyLanguage` of `ChatOptions` and `ChatTurnRequest`; null stays automatic | Two options for the same thing could contradict each other |
| RL2 | Tag or name | Both. A tag becomes its English name in the prompt (`de`: German); a name stays as it is | Applications store tags, models follow names better, and existing calls with names go on |
| RL3 | Where a model says its languages | `ChatModelFacts` in the catalog, `ChatModelInfo` at the open model. The application passes the list from one to the other through the options of the model | The packages Models and Chat do not reference each other, and `ChatModelInfo` works for every `IChatModel` |
| RL4 | No list | Null, and it means "not restricted". Never read as "no language" | Models and applications of today have no list and must go on as before |
| RL5 | Lists for the built-in models | None yet | Their publishers name examples, not a complete list. A list that is too short would refuse questions the model can answer |
| RL6 | `general.languages` in a GGUF header | Not read | It is a tag of the repository, often missing or only `en`, and would refuse languages without anybody having decided it |
| RL7 | Error or warning | `ChatFailureException`, as for images a model cannot read | A warning would come with an answer in the wrong language |
| RL8 | One code or two (automatic, fixed) | One, `ChatLanguageUnsupported` | The application knows whether it has fixed a language |
| RL9 | When it is checked | Before the conversation is loaded and the search runs | A turn that cannot succeed costs nothing |
| RL10 | How tags are compared | One must be the beginning of the other, part by part, ignoring case: `de-AT` and `de` match, `pt-PT` and `pt-BR` do not. `nb` and `nn` match `no`, `zh-TW` matches `zh-Hant`, `iw` is `he` | A list with `de` covers its regions, and a list with `pt-BR` covers a question that is recognised as `pt` only |
| RL11 | A public comparison | `ChatModelInfo.SupportsReplyLanguage` | An application that greys out a remembered language must come to the same result as the turn |
| RL12 | Recognition: a package, a model or own code | Own code, internal: the script, then frequent words and letters; about 80 languages | The engine has none to reuse; a package brings a dependency and large tables; asking the model needs a generation for each question |
| RL13 | When it runs | Only in automatic mode with a list | Otherwise its result would not change anything |
| RL14 | Whether the prompt names the recognised language | No. The rule stays "Answer in the language of the user's question" | The default prompt is promised to stay byte for byte, and a wrong guess between close languages would make a right answer wrong |
| RL15 | A question whose language is not clear (`OK`, a name, only code) | It is answered, with the rule of RL14 | A refusal without a reason is worse; the engine could not even name the language |
| RL16 | Close languages (Danish and Norwegian, Croatian and Serbian) | All that fit nearly as well count, and one supported is enough | The same reason |
| RL17 | Code, addresses and quoted text in a question | Code in backquotes, addresses, file names and words in capitals do not count. The first and the last line count on their own too | A German question about English text or SQL is a German question |

## Recognition

1. Leave out code, addresses and names of files; read at most 2,000 characters.
2. Count the words of each script. A script that only one language uses decides (Greek, Hebrew, Thai, Korean ...). Japanese is told from Chinese by its kana.
3. In the Latin, Cyrillic, Arabic, Hebrew and Devanagari scripts, words and letters decide. Each word gives its language a share; a word that several languages
   have gives each one less.
4. The best language counts when the evidence is enough. Those that come close count too, the best one first.
5. Words of two scripts: foreign names in a question do not count against it. When it is not clear which one is the question, no language is recognised.

Measured with 85 short questions in 13 languages that were written without a look at the word lists: none was refused for a model that supports its language. At
first 18 were not recognised; after everyday words were added to the lists, 5 are not. Known limits: [LIMITS.md](../LIMITS.md), "Language of a question".

## Tests

`ReplyLanguageTests` of `ContextIndex.Engine.Chat.Tests`: recognition in many languages and scripts, also with product names and code in the question; a fixed
language wins over every question; questions in a supported language are never refused; the code instead of an answer, with no request to the search or the model; no list accepts everything and leaves the prompt
as it was; comparison of tags. The packages Models, Chat.LlamaCpp and Chat.OpenAICompatible test that the list is checked and arrives in `ChatModelInfo`.
