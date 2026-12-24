using SolciteEngine.Editor;
using SolciteEngine.Gui;

namespace SolciteEngine.Tests;

/// <summary>The code editor's text (editing and undo) and what it colours. Nothing here needs a window.</summary>
public class TextBufferTests
{
    private static TextBuffer At(string text, int line, int column)
    {
        var buffer = new TextBuffer(text);
        buffer.MoveTo(new TextPos(line, column));
        return buffer;
    }

    [Fact]
    public void Text_KeepsItsLineBreaks()
    {
        Assert.Equal("a\r\nb\r\n", new TextBuffer("a\r\nb\r\n").Text);
        Assert.Equal("a\nb", new TextBuffer("a\nb").Text);
        Assert.Equal(3, new TextBuffer("a\r\nb\r\n").Lines.Count);
    }

    [Fact]
    public void Insert_ReplacesTheSelection_AcrossLines()
    {
        var buffer = new TextBuffer("one\ntwo\nthree");
        buffer.Select(new TextPos(0, 1), new TextPos(2, 2));
        Assert.Equal("ne\ntwo\nth", buffer.SelectedText);

        buffer.Insert("X\nY");
        Assert.Equal("oX\nYree", buffer.Text);
        Assert.Equal(new TextPos(1, 1), buffer.Caret);
    }

    [Fact]
    public void Typing_UndoesAsOneStep_AndRedoes()
    {
        var buffer = At("", 0, 0);
        foreach (char c in "abc") buffer.Type(c.ToString());

        Assert.True(buffer.Undo());
        Assert.Equal("", buffer.Text);
        Assert.False(buffer.IsModified);
        Assert.True(buffer.Redo());
        Assert.Equal("abc", buffer.Text);
        Assert.True(buffer.IsModified);
    }

    [Fact]
    public void Undo_BackToTheSavedText_IsNotModified()
    {
        var buffer = At("a", 0, 1);
        buffer.Type("b");
        buffer.MarkSaved();
        buffer.Type("c");
        Assert.True(buffer.IsModified);

        buffer.Undo();
        Assert.Equal("ab", buffer.Text);
        Assert.False(buffer.IsModified);
    }

    [Fact]
    public void NewLine_BetweenBraces_Indents()
    {
        var buffer = At("    if (x) {}", 0, 12);
        buffer.NewLine();
        Assert.Equal("    if (x) {\n        \n    }", buffer.Text);
        Assert.Equal(new TextPos(1, 8), buffer.Caret);
    }

    [Fact]
    public void ClosingBrace_OnAnEmptyLine_MovesBackOneLevel()
    {
        var buffer = At("{\n        ", 1, 8);
        buffer.Type("}");
        Assert.Equal("{\n    }", buffer.Text);
    }

    [Fact]
    public void Backspace_InTheIndentation_RemovesALevel()
    {
        var buffer = At("        x", 0, 8);
        buffer.Backspace();
        Assert.Equal("    x", buffer.Text);
    }

    [Fact]
    public void Indent_AndOutdent_TheSelectedLines()
    {
        var buffer = new TextBuffer("a\nb\nc");
        buffer.Select(new TextPos(0, 0), new TextPos(2, 0));   // the third line is not touched
        buffer.Indent();
        Assert.Equal("    a\n    b\nc", buffer.Text);
        buffer.Outdent();
        Assert.Equal("a\nb\nc", buffer.Text);
    }

    [Fact]
    public void ToggleComment_CommentsAndUncomments()
    {
        var buffer = new TextBuffer("    a();\n    b();");
        buffer.SelectAll();
        buffer.ToggleComment();
        Assert.Equal("    // a();\n    // b();", buffer.Text);
        buffer.ToggleComment();
        Assert.Equal("    a();\n    b();", buffer.Text);
    }

    [Fact]
    public void UpAndDown_KeepTheColumn_AcrossAShorterLine()
    {
        var buffer = At("abcdef\nx\nabcdef", 0, 5);
        buffer.MoveLines(1);
        Assert.Equal(new TextPos(1, 1), buffer.Caret);
        buffer.MoveLines(1);
        Assert.Equal(new TextPos(2, 5), buffer.Caret);
    }

    [Fact]
    public void Tabs_ReachTheNextStop()
    {
        var buffer = new TextBuffer("a\tb");
        Assert.Equal(4, buffer.VisualColumn(0, 2));
        Assert.Equal(2, buffer.ColumnAt(0, 4));
    }

    private static string Word(string text, Token token) => text.Split('\n')[0].Substring(token.Start, token.Length);

    [Fact]
    public void CSharp_ColoursKeywordsTypesAndComments()
    {
        const string code = "public class Door : Script { float Speed = 2f; } // hi";
        var tokens = SyntaxHighlight.CSharp(code)[0];
        TokenKind KindOf(string word) => tokens.First(t => Word(code, t) == word).Kind;

        Assert.Equal(TokenKind.Keyword, KindOf("public"));
        Assert.Equal(TokenKind.Type, KindOf("Door"));
        Assert.Equal(TokenKind.Type, KindOf("Script"));
        Assert.Equal(TokenKind.Number, KindOf("2f"));
        Assert.Equal(TokenKind.Comment, KindOf("// hi"));
    }

    [Fact]
    public void Comments_OverSeveralLines_AreColouredOnEach()
    {
        foreach (var lines in new[] { SyntaxHighlight.CSharp("/* a\nb */"), SyntaxHighlight.Shader("/* a\r\nb */") })
        {
            Assert.Equal(new Token(0, 4, TokenKind.Comment), Assert.Single(lines[0]));
            Assert.Equal(new Token(0, 4, TokenKind.Comment), Assert.Single(lines[1]));
        }
    }

    [Fact]
    public void Shader_ColoursItsLanguage()
    {
        const string code = "surface { albedo = mix(base, vec3(1.5), 0.5); }";
        var tokens = SyntaxHighlight.Shader(code)[0];
        TokenKind KindOf(string word) => tokens.First(t => Word(code, t) == word).Kind;

        Assert.Equal(TokenKind.Keyword, KindOf("surface"));
        Assert.Equal(TokenKind.Variable, KindOf("albedo"));
        Assert.Equal(TokenKind.Function, KindOf("mix"));
        Assert.Equal(TokenKind.Type, KindOf("vec3"));
        Assert.Equal(TokenKind.Number, KindOf("1.5"));
    }

    [Theory]
    [InlineData("line 3: expected 'param ...'")]
    [InlineData("0:3(5): error: `foo' undeclared")]
    [InlineData("0(3) : error C1008: undefined variable")]
    [InlineData("ERROR: 0:3: 'foo' : undeclared identifier")]
    public void ShaderErrors_FindTheLine(string error)
    {
        Assert.Equal(2, Assert.Single(SyntaxHighlight.ShaderErrors(error)).Key);
    }

    [Fact]
    public void ScriptErrors_OnlyTheFilesOwn()
    {
        var errors = SyntaxHighlight.ScriptErrors(new[] { "Door.cs(4,9): CS0103 no 'x'", "Other.cs(1,1): CS1002 ; expected" }, "Door.cs");
        Assert.Equal((3, "CS0103 no 'x'"), (Assert.Single(errors).Key, errors[3]));
    }
}
