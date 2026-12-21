// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Filters;
using UglyToad.PdfPig.Geometry;
using UglyToad.PdfPig.Graphics;
using UglyToad.PdfPig.Graphics.Operations;
using UglyToad.PdfPig.Outline.Destinations;
using UglyToad.PdfPig.Parser;
using UglyToad.PdfPig.Parser.Parts;
using UglyToad.PdfPig.PdfFonts;
using UglyToad.PdfPig.Tokenization.Scanner;
using UglyToad.PdfPig.Tokens;

namespace ContextIndex.Engine.Analyzers.Pdf;

/// <summary>
/// How many form XObjects a page draws inside each other, counted up to <see cref="PdfHelper.MaxFormDepth"/> + 1. PdfPig draws a form
/// inside a form with recursion, and it only leaves out a form that draws itself by its own name: forms that draw each other, or 20,000
/// forms inside each other, end the stack of the reader. This pass runs the code of PdfPig that the reading of the page runs, with the same
/// resources, but only the operator that draws an XObject, and it goes no deeper than the limit. So the page is refused before it is read,
/// on every system at the same depth.
/// </summary>
/// <param name="Depth">The deepest level; above the limit the pass stopped.</param>
internal sealed record FormNesting(int Depth)
{
    private static readonly FormNesting Flat = new(0);

    /// <summary>
    /// The page factory that <c>PdfDocument.AddPageFactory</c> creates with the parts of the document. A page
    /// whose resources have no XObject except images draws no form: its content is not even decoded.
    /// </summary>
    public sealed class Factory : IPageFactory<FormNesting>
    {
        private readonly IPdfTokenScanner _scanner;
        private readonly Pages _pages;

        public Factory(
            IPdfTokenScanner pdfScanner, IResourceStore resourceStore, ILookupFilterProvider filterProvider, IPageContentParser pageContentParser,
            ParsingOptions parsingOptions)
        {
            _scanner = pdfScanner;
            _pages = new Pages(pdfScanner, resourceStore, filterProvider, pageContentParser, parsingOptions);
        }

        public FormNesting Create(int number, DictionaryToken dictionary, PageTreeMembers pageTreeMembers, NamedDestinations namedDestinations) =>
            MayDrawForms(dictionary, pageTreeMembers) ? _pages.Create(number, dictionary, pageTreeMembers, namedDestinations) : Flat;

        /// <summary>
        /// The page draws from the resources of its page tree nodes and its own; a form only from those of a form it is drawn in. Anything
        /// that is not an image counts as a form here.
        /// </summary>
        private bool MayDrawForms(DictionaryToken page, PageTreeMembers members)
        {
            IEnumerable<DictionaryToken> resources = members.ParentResources;
            if (page.TryGet(NameToken.Resources, _scanner, out DictionaryToken? own))
            {
                resources = resources.Append(own);
            }
            foreach (var dictionary in resources)
            {
                if (!dictionary.TryGet(NameToken.Xobject, _scanner, out DictionaryToken? xObjects))
                {
                    continue;
                }
                foreach (var value in xObjects.Data.Values)
                {
                    if (DirectObjectFinder.TryGet(value, _scanner, out StreamToken? stream)
                        && !(stream.StreamDictionary.TryGet(NameToken.Subtype, out var subtype) && NameToken.Image.Equals(subtype)))
                    {
                        return true;
                    }
                }
            }
            return false;
        }
    }

    /// <summary>Decodes and parses the content of the page as PdfPig does for the page itself.</summary>
    private sealed class Pages(
        IPdfTokenScanner pdfScanner, IResourceStore resourceStore, ILookupFilterProvider filterProvider, IPageContentParser pageContentParser,
        ParsingOptions parsingOptions)
        : BasePageFactory<FormNesting>(pdfScanner, resourceStore, filterProvider, pageContentParser, parsingOptions)
    {
        protected override FormNesting ProcessPage(
            int pageNumber, DictionaryToken dictionary, NamedDestinations namedDestinations, MediaBox mediaBox, CropBox cropBox,
            UserSpaceUnit userSpaceUnit, PageRotationDegrees rotation, TransformationMatrix initialMatrix,
            IReadOnlyList<IGraphicsStateOperation> operations) =>
            new Forms(pageNumber, ResourceStore, PdfScanner, PageContentParser, FilterProvider, cropBox, userSpaceUnit, rotation, initialMatrix, ParsingOptions)
                .Process(pageNumber, operations);
    }

    /// <summary>
    /// Runs only the operator <c>Do</c>. PdfPig finds the XObject, loads the resources of a form, decodes and parses its content and leaves
    /// out a form that draws itself by name, exactly as when it reads the page; this class only counts the levels and draws nothing.
    /// </summary>
    private sealed class Forms(
        int pageNumber, IResourceStore resourceStore, IPdfTokenScanner pdfScanner, IPageContentParser pageContentParser,
        ILookupFilterProvider filterProvider, CropBox cropBox, UserSpaceUnit userSpaceUnit, PageRotationDegrees rotation,
        TransformationMatrix initialMatrix, ParsingOptions parsingOptions)
        : BaseStreamProcessor<FormNesting>(
            pageNumber, resourceStore, pdfScanner, pageContentParser, filterProvider, cropBox, userSpaceUnit, rotation, initialMatrix,
            parsingOptions)
    {
        private int _depth;
        private int _deepest;

        public override FormNesting Process(int pageNumberCurrent, IReadOnlyList<IGraphicsStateOperation> operations)
        {
            ProcessOperations(operations);
            return new FormNesting(_deepest);
        }

        protected override void ProcessOperations(IReadOnlyList<IGraphicsStateOperation> operations)
        {
            foreach (var operation in operations)
            {
                if (_deepest > PdfHelper.MaxFormDepth)
                {
                    return;
                }
                if (operation is InvokeNamedXObject)
                {
                    operation.Run(this);
                }
            }
        }

        /// <summary>The level of the form is counted before PdfPig reads it; one level above the limit is not read.</summary>
        protected override void ProcessFormXObject(StreamToken formStream, NameToken xObjectName)
        {
            _depth++;
            try
            {
                _deepest = Math.Max(_deepest, _depth);
                if (_depth <= PdfHelper.MaxFormDepth)
                {
                    base.ProcessFormXObject(formStream, xObjectName);
                }
            }
            finally
            {
                _depth--;
            }
        }

        public override void RenderGlyph(
            IFont font, CurrentGraphicsState currentState, double fontSize, double pointSize, int code, string unicode, long currentOffset,
            in TransformationMatrix renderingMatrix, in TransformationMatrix textMatrix, in TransformationMatrix transformationMatrix,
            CharacterBoundingBox characterBoundingBox)
        {
        }

        protected override void RenderXObjectImage(XObjectContentRecord xObjectContentRecord)
        {
        }

        protected override void RenderInlineImage(InlineImage inlineImage)
        {
        }

        public override void BeginSubpath()
        {
        }

        public override PdfPoint? CloseSubpath() => null;

        public override void StrokePath(bool close)
        {
        }

        public override void FillPath(FillingRule fillingRule, bool close)
        {
        }

        public override void FillStrokePath(FillingRule fillingRule, bool close)
        {
        }

        public override void MoveTo(double x, double y)
        {
        }

        public override void BezierCurveTo(double x2, double y2, double x3, double y3)
        {
        }

        public override void BezierCurveTo(double x1, double y1, double x2, double y2, double x3, double y3)
        {
        }

        public override void LineTo(double x, double y)
        {
        }

        public override void Rectangle(double x, double y, double width, double height)
        {
        }

        public override void EndPath()
        {
        }

        public override void ClosePath()
        {
        }

        public override void ModifyClippingIntersect(FillingRule clippingRule)
        {
        }

        protected override void ClipToRectangle(PdfRectangle rectangle, FillingRule clippingRule)
        {
        }

        public override void BeginMarkedContent(NameToken name, NameToken? propertyDictionaryName, DictionaryToken? properties)
        {
        }

        public override void EndMarkedContent()
        {
        }

        public override void PaintShading(NameToken shadingName)
        {
        }
    }
}
