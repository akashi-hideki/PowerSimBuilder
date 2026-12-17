using System;
using ScintillaNET;
using Xunit;

namespace PowerSimBuilder.Tests.ComponentEdit
{
    /// <summary>
    /// Regression tests for fold marker configuration.
    /// Trap #126: marker 25-31 mis-mapping broke click-to-fold.
    /// Uses Test_TextEditor (exposed via PythonEditorForm.Physics.cs).
    ///
    /// Note: ScintillaNET's Line class has no IsFoldPoint / IsExpanded.
    /// We use FoldLevelFlags.Header and SCI_GETFOLDEXPANDED instead.
    /// </summary>
    [Collection("WinForms")]
    public class PythonEditorFormFoldTests
    {
        private const int SCI_GETFOLDEXPANDED = 2230;

        // ScintillaNET computes FoldLevelFlags only when the lexer runs.
        // Headless tests run on an STA thread and force Colorize/DoEvents explicitly.
        private static void WithEditor(string code, Action<PythonEditorForm, Scintilla> body)
        {
            StaTestRunner.Run(() =>
            {
                using var form = new PythonEditorForm(
                    filePath: null,
                    enableRunButtons: false,
                    initialCode: "def foo():\n    pass\n",
                    initialTEnd: 5.0);
                var editor = form.Test_TextEditor;
                if (!editor.IsHandleCreated) editor.CreateControl();
                if (code != null)
                {
                    form.SetPythonCode(code);
                    editor.Colorize(0, -1);
                    System.Windows.Forms.Application.DoEvents();
                }
                body(form, editor);
            });
        }

        private static bool IsFoldPoint(Line line)
            => line.FoldLevelFlags.HasFlag(FoldLevelFlags.Header);

        private static bool IsFoldExpanded(Scintilla editor, int lineIndex)
            => editor.DirectMessage(SCI_GETFOLDEXPANDED,
                   new IntPtr(lineIndex), IntPtr.Zero) != IntPtr.Zero;

        // ============================================================
        // Trap #126: Marker 25-31 must match SC_MARKNUM_* constants.
        //   25 = FOLDEREND     -> BoxPlusConnected
        //   26 = FOLDEROPENMID -> BoxMinusConnected
        //   27 = FOLDERMIDTAIL -> TCorner
        //   28 = FOLDERTAIL    -> LCorner
        //   29 = FOLDERSUB     -> VLine
        //   30 = FOLDER (HEAD, collapsed) -> BoxPlus
        //   31 = FOLDEROPEN (HEAD, expanded) -> BoxMinus
        // ============================================================
        [Theory]
        [InlineData(25, MarkerSymbol.BoxPlusConnected)]
        [InlineData(26, MarkerSymbol.BoxMinusConnected)]
        [InlineData(27, MarkerSymbol.TCorner)]
        [InlineData(28, MarkerSymbol.LCorner)]
        [InlineData(29, MarkerSymbol.VLine)]
        [InlineData(30, MarkerSymbol.BoxPlus)]
        [InlineData(31, MarkerSymbol.BoxMinus)]
        public void MarkerSymbols_MatchScintillaConstant(int index, MarkerSymbol expected)
        {
            WithEditor(null, (_, editor) =>
            {
                Assert.Equal(expected, editor.Markers[index].Symbol);
            });
        }

        // ============================================================
        // Fold margin configuration
        // ============================================================
        [Fact]
        public void FoldMargin_IsSymbolType_AndSensitive()
        {
            WithEditor(null, (_, editor) =>
            {
                var m = editor.Margins[1];
                Assert.Equal(MarginType.Symbol, m.Type);
                Assert.True(m.Sensitive,
                    "Margin 1 must be Sensitive to accept clicks");
                Assert.True(m.Width > 0,
                    "Margin 1 must have non-zero width");
            });
        }

        // ============================================================
        // Fold point detection at def / class lines
        // ============================================================
        [Fact]
        public void SetPythonCode_DefLine_IsFoldPoint()
        {
            WithEditor("def foo():\n    x = 1\n    y = 2\n", (_, editor) =>
            {
                Assert.True(IsFoldPoint(editor.Lines[0]),
                    "def line must be a fold point");
            });
        }

        [Fact]
        public void SetPythonCode_ClassAndDef_BothFoldPoints()
        {
            WithEditor(
                "class A:\n" +
                "    def __init__(self):\n" +
                "        pass\n" +
                "    def run(self):\n" +
                "        pass\n",
                (_, editor) =>
                {
                    Assert.True(IsFoldPoint(editor.Lines[0]), "class line");
                    Assert.True(IsFoldPoint(editor.Lines[1]), "__init__ line");
                    Assert.True(IsFoldPoint(editor.Lines[3]), "run line");
                });
        }

        [Fact]
        public void SetPythonCode_NonBlockLine_NotFoldPoint()
        {
            WithEditor("x = 1\ny = 2\n", (_, editor) =>
            {
                Assert.False(IsFoldPoint(editor.Lines[0]));
                Assert.False(IsFoldPoint(editor.Lines[1]));
            });
        }

        // ============================================================
        // Fold toggle behavior
        // ============================================================
        [Fact]
        public void ToggleFold_ChangesExpandedState()
        {
            WithEditor("def foo():\n    a = 1\n    b = 2\n", (_, editor) =>
            {
                var line = editor.Lines[0];
                Assert.True(IsFoldPoint(line), "precondition: def must be fold point");

                bool before = IsFoldExpanded(editor, 0);
                line.ToggleFold();
                Assert.NotEqual(before, IsFoldExpanded(editor, 0));

                line.ToggleFold();
                Assert.Equal(before, IsFoldExpanded(editor, 0));
            });
        }
    }
}
