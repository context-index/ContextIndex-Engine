<!-- Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# Limit of the computing time for a chat model

Status: decided on 2026-12-24 and implemented with this page. No open question.

`ResourceLimits.GpuLimits` limits the memory of a GPU. An application also wants to say "use at most 30 percent of the GPU", and means its time: the GPU
computes for 30 percent of the time and is free for the others, so that the computer stays usable, cool and quiet. Applications did this themselves with
pauses between the tokens. The engine is the better place, because only it knows when a step begins and ends, and which answers share a device.

## Can the engine do it?

Yes. llama.cpp has no switch for it, but a step (one token, or one part of the prompt of at most 512 tokens) is one call that returns when it is computed.
Between two calls nothing computes, and there the engine can wait. It cannot interrupt a step.

`LlamaCppModelOptions.BeforeToken` is not enough: it does not see how long the device computed, a long prompt is one step for it, and answers at the same time do not
know of each other.

## API

```csharp
// ContextIndex.Engine.Abstractions
public sealed record ResourceLimits
{
    public int? MaxGpuTimePercent { get; init; }    // 1 to 100; null and 100: no limit
    public int? MaxCpuTimePercent { get; init; }    // the same for the processor
}

// ContextIndex.Engine.Chat.LlamaCpp
public sealed record LlamaCppModelStatus
{
    public int? MaxGpuTimePercent { get; init; }    // the limit that counts now for the loaded model; null: none
    public int? MaxCpuTimePercent { get; init; }
}
```

The limits belong to `WorkKind.Chat` of `LlamaCppModelOptions.Budget`, as all others. Without them, the calls to llama.cpp and their order are the ones of before.

## How it works

**What is measured.** The time a step really took, not an estimate from tokens per second: a step takes longer with a longer context, a first part of the prompt much
longer than a token, and everything longer beside another program. For the GPU it is the time from the call until its result is there, without the choice of the token,
which the processor does. For the processor it is the whole step.

**When to wait.** Each device has an account. A step adds its time. Time that passes, also the time of the step itself, takes off its share. With a share *p*, a step of
the length *b* so needs a rest of *b x (100 - p) / p*. Before a step the device rests until the account is down to what the share allows in the **window of 250 ms**.

- The window makes up for timers. Windows can wake a thread 15 ms late, longer than many tokens take; with a rest after each token and no memory, a limit of 50
  percent became one of 35. What a late timer lost, the next steps get back.
- The guarantee: in any period, the device computes for at most its share of the period and of 250 ms, and one step more. A device that was idle for an hour saves up no more.
- The rest comes before a step, not after it: a token is passed on at once, and the end of an answer does not wait. The next answer rests for it.

**Answers at the same time.** Without a limit each answer computes when it wants, on its own thread and context, and the driver shares the device. With one, a step first waits for
its **turn**: one step at a time on the device, in the order in which they asked, so that the answers go on token by token. Only then is the time of a step the time the device
is busy. The account belongs to the device, so the answers share the limit, whoever computes. The place for all this is where the loop already waits for a pause and for
`BeforeToken`; there is no second scheduler.

**What "a device" is.** A GPU by its id, or the processor, for one budget object. Models with the same `IResourceBudget` share the account; models with different ones do
not know of each other, as with all other limits.

**A long prompt** is read in its parts, with a rest between them. A prompt with images is one step, and the rest follows after it.

## With the other limits

| Limit | Together |
|---|---|
| `GpuLimits`, `MaxGpuMemoryPercent` | independent. The memory decides how many layers go to the GPU, the time how long they compute. A changed time never loads the model again |
| `MaxThreads` | independent. It says how many threads compute, `MaxCpuTimePercent` for which part of the time. 8 threads for 50 percent of the time are a quarter of a processor with 16 |
| both shares, model whole on the GPU | only that of the GPU counts |
| both shares, model on the processor | only that of the processor counts |
| both shares, model on both | a step counts for both, because llama.cpp does not say which of them computed; the lower share wins, and each device is below its own |
| `Pause` | a pause that begins while the device rests counts before the next token |

## The threads of the processor

Pauses alone are not enough here. On Windows and Linux llama.cpp computes with OpenMP, whose threads do not sleep after a step: they go on running for a while, to be fast at the next one. The rests were
then as expensive as the work. Measured with 4 threads and a limit of 50 percent: 164 percent of 4 threads, more than without a limit, because every step could begin on another thread
of .NET, each with OpenMP threads of its own.

When the first model of the process is opened with a `MaxCpuTimePercent` below 100, the engine sets the variable `OMP_WAIT_POLICY` to `PASSIVE` before it loads the library, unless it has a value: the
threads then sleep while they wait. It works on Windows only, and only then: OpenMP reads it once. A limit that is set later makes the answers slower, but the processor is not free in the rests.

Tried and left out: a new thread for every step, so that its OpenMP threads end with it. With a limit of 50 percent the processor was still busy for 83 percent, and together with
`PASSIVE` answers sometimes nearly stood still.

An application whose user can change the limit at any time sets the variable itself, before the first model. It costs speed also without a limit, so the engine does not do it for everybody.

## Decisions

| # | Question | Decision |
|---|---|---|
| BT1 | Members of `GpuLimit`, or of `ResourceLimits` | `ResourceLimits`. One percentage for the GPU is what is needed, and it need not know the id of the GPU. A limit per GPU can be added. |
| BT2 | 0 percent | Refused. An answer would never end; `AllowGpu = false` and `Pause` say what is meant. |
| BT3 | Time or tokens | Time. A rate of tokens is another share on every computer and in every part of an answer. |
| BT4 | The window | 250 ms: enough for late timers, too short to be noticed. |
| BT5 | Answers at the same time | Turns, only with a limit. Overlapping steps would leave the device busy without a gap. |
| BT6 | When a changed limit counts | From the next token, and a rest ends within a second when the limit is raised or removed. The other limits stay with the start of an answer: they need the model to be loaded again. |
| BT7 | Embeddings | No effect, and documented so. |
| BT8 | Where the limit is shown | In `LlamaCppModelStatus`, beside the GPU and its layers. `ChatModelInfo` has what does not change. |
| BT9 | A limit of the processor that is set late | Documented, not refused: the answer does become slower, and the variable solves it. |

## Tests

`BusyTimeTests` uses a clock that jumps, so the shares are exact, also with three answers at the same time and timers that are 15 ms late. `RealBusyTimeTests` measures real devices; the numbers are in
[MEASUREMENTS.md](../MEASUREMENTS.md), "Computing time of a chat model".
