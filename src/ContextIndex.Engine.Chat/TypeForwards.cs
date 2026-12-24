// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Runtime.CompilerServices;
using ContextIndex.Engine.Chat;

// Published here in 0.1.0-preview.4. They are contracts now, so that a store can keep conversations without the chat package.
[assembly: TypeForwardedTo(typeof(ChatSource))]
[assembly: TypeForwardedTo(typeof(ChatTurn))]
[assembly: TypeForwardedTo(typeof(IConversationStore))]
