// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
using ContextIndex.Samples.ChatWithApproval;
using ContextIndex.Samples.DocumentsAndCode;
using ContextIndex.Samples.Facts;
using ContextIndex.Samples.IndexAndSearch;
using ContextIndex.Samples.ScheduledReindex;
using ContextIndex.Samples.SemanticSearch;
using ContextIndex.Samples.SignedEdition;

namespace ContextIndex.Engine.Samples.Tests;

/// <summary>Every sample runs end to end, as a stranger runs it, and prints what its README promises.</summary>
public sealed class SampleTests
{
    /// <summary>Environment variable with a models folder that holds <c>multilingual-e5-small</c>. Without it the semantic sample is skipped.</summary>
    private const string ModelsVariable = "CONTEXTINDEX_SAMPLE_MODELS";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Index_and_search_finds_English_and_Arabic_notes()
    {
        var output = new StringWriter();

        var exitCode = await IndexAndSearchSample.RunAsync([], output, Ct);

        var text = output.ToString();
        Assert.Equal(0, exitCode);
        Assert.Contains("Indexed 4 documents (0 rejected), run Completed.", text);
        Assert.Contains("Second run: 4 documents unchanged.", text);
        Assert.Contains("budget-notes.md", text);
        Assert.Contains("arabic-budget.md", text);
    }

    [Fact]
    public async Task Signed_edition_names_its_publisher_and_a_changed_copy_is_found()
    {
        var output = new StringWriter();

        var exitCode = await SignedEditionSample.RunAsync(output, Ct);

        var text = output.ToString();
        Assert.Equal(0, exitCode);
        Assert.Contains("The edition: Valid, published by Example University Press", text);
        Assert.Contains("Found in: danube.md", text);
        Assert.Contains("The changed copy: ContentChanged", text);
    }

    [Fact]
    public async Task Semantic_search_finds_a_cat_by_its_meaning()
    {
        var models = Environment.GetEnvironmentVariable(ModelsVariable);
        Assert.SkipUnless(!string.IsNullOrEmpty(models) && Directory.Exists(Path.Combine(models, SemanticSearchSample.ModelId)),
            $"Set {ModelsVariable} to a folder with the model {SemanticSearchSample.ModelId} to run this sample.");
        var output = new StringWriter();

        var exitCode = await SemanticSearchSample.RunAsync([models!, "a pet that likes sleeping in the sun"], output, Ct);

        Assert.Equal(0, exitCode);
        Assert.Contains("Embedded", output.ToString());
        Assert.Contains("animals.txt", output.ToString());
    }

    [Fact]
    public async Task Semantic_search_explains_itself_without_a_model_folder()
    {
        var output = new StringWriter();

        var exitCode = await SemanticSearchSample.RunAsync([], output, Ct);

        Assert.Equal(2, exitCode);
        Assert.Contains("Usage: SemanticSearch", output.ToString());
    }

    [Fact]
    public async Task Chat_approves_the_reading_tool_refuses_the_writing_tool_and_audits_both()
    {
        var output = new StringWriter();

        var exitCode = await ChatWithApprovalSample.RunAsync([], output, Ct);

        var text = output.ToString();
        Assert.Equal(0, exitCode);
        Assert.Contains("(ReadIndex)", text);
        Assert.Contains("-> approved", text);
        Assert.Contains("-> refused", text);
        Assert.Contains("Audit: read_note Completed, approved True", text);
        Assert.Contains("Audit: delete_note Refused, approved False", text);
        Assert.Contains("The approved travel budget is 12,000 euros [P1] [D1].", text);
        Assert.Contains("unknown citations: 0", text);
    }

    [Fact]
    public async Task Scheduled_reindex_runs_at_the_start_and_when_the_virtual_hour_has_passed()
    {
        var output = new StringWriter();

        var exitCode = await ScheduledReindexSample.RunAsync([], output, Ct);

        var text = output.ToString();
        Assert.Equal(0, exitCode);
        Assert.Contains("Start: run Completed; found 2 of 3 notes.", text);
        Assert.Contains("After 59 minutes: no run yet", text);
        Assert.Contains("After 61 minutes: run Completed (Rescan); found 3 of 3 notes.", text);
    }

    [Fact]
    public async Task Documents_and_code_finds_a_pdf_page_a_heading_and_a_code_line()
    {
        var output = new StringWriter();

        var exitCode = await DocumentsAndCodeSample.RunAsync([], output, Ct);

        var text = output.ToString();
        Assert.Equal(0, exitCode);
        Assert.Contains("Indexed 5 documents, 0 rejected.", text);
        Assert.Contains("report.pdf", text);
        Assert.Contains("InvoiceReader.cs", text);
        Assert.Contains("status.html", text);
        Assert.Contains("handbook.md", text);
    }

    [Fact]
    public async Task Facts_lead_from_a_supplier_to_the_recipes_that_need_it()
    {
        var output = new StringWriter();

        var exitCode = await FactsSample.RunAsync(output, Ct);

        var text = output.ToString();
        Assert.Equal(0, exitCode);
        Assert.Contains("recipes: 3 documents indexed, 3 sets of facts, 0 unchanged.", text);
        Assert.Contains("Saffron is used by recipe/paella (paella.md:6)", text);
        Assert.Contains("Linked: 1 use of curcuma means turmeric.", text);
        Assert.Contains("Without the Spice Market there is no Carrot curry, no Lentil soup, no Paella.", text);
        Assert.Contains("recipes: 0 documents indexed, 0 sets of facts, 3 unchanged.", text);
    }
}
