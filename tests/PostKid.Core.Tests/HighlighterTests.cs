using PostKid.Core.Text;

namespace PostKid.Core.Tests;

public class JsonHighlighterTests
{
    private static List<(string Text, JsonTokenKind Kind)> Run(string json) =>
        JsonHighlighter.Tokenize(json).Select(t => (json.Substring(t.Start, t.Length), t.Kind)).ToList();

    [Fact]
    public void Colours_keys_values_and_punctuation()
    {
        var tokens = Run("{\n  \"id\" : 42,\n  \"name\": \"Ann \\\"A\\\"\",\n  \"ok\": true, \"x\": null, \"n\": -1.5e3\n}");
        Assert.Equal(
        [
            ("{", JsonTokenKind.Punctuation),
            ("\"id\"", JsonTokenKind.Key), (":", JsonTokenKind.Punctuation), ("42", JsonTokenKind.Number), (",", JsonTokenKind.Punctuation),
            ("\"name\"", JsonTokenKind.Key), (":", JsonTokenKind.Punctuation), ("\"Ann \\\"A\\\"\"", JsonTokenKind.String), (",", JsonTokenKind.Punctuation),
            ("\"ok\"", JsonTokenKind.Key), (":", JsonTokenKind.Punctuation), ("true", JsonTokenKind.Literal), (",", JsonTokenKind.Punctuation),
            ("\"x\"", JsonTokenKind.Key), (":", JsonTokenKind.Punctuation), ("null", JsonTokenKind.Literal), (",", JsonTokenKind.Punctuation),
            ("\"n\"", JsonTokenKind.Key), (":", JsonTokenKind.Punctuation), ("-1.5e3", JsonTokenKind.Number),
            ("}", JsonTokenKind.Punctuation),
        ], tokens);
    }

    [Fact]
    public void Variables_stand_out_inside_and_outside_strings()
    {
        var tokens = Run("{\"auth\": \"Bearer {{token}}\", \"id\": {{ userId }}}");
        Assert.Contains(("\"Bearer ", JsonTokenKind.String), tokens);
        Assert.Contains(("{{token}}", JsonTokenKind.Variable), tokens);
        Assert.Contains(("\"", JsonTokenKind.String), tokens);
        Assert.Contains(("{{ userId }}", JsonTokenKind.Variable), tokens);
        Assert.Equal(("}", JsonTokenKind.Punctuation), tokens[^1]);
    }

    [Fact]
    public void Nested_braces_are_not_mistaken_for_variables()
    {
        var tokens = Run("{{\"a\":1}}");
        Assert.Equal(("{", JsonTokenKind.Punctuation), tokens[0]);
        Assert.Equal(("{", JsonTokenKind.Punctuation), tokens[1]);
        Assert.Equal(("\"a\"", JsonTokenKind.Key), tokens[2]);
    }

    [Fact]
    public void Survives_half_typed_input_and_comments()
    {
        var json = "{\n  // note\n  \"a\": \"unterminated\n  \"b\": /* c */ tru";
        var tokens = Run(json);
        Assert.Contains(("// note", JsonTokenKind.Comment), tokens);
        Assert.Contains(("\"unterminated", JsonTokenKind.String), tokens);
        Assert.Contains(("\"b\"", JsonTokenKind.Key), tokens);
        Assert.Contains(("/* c */", JsonTokenKind.Comment), tokens);
        Assert.DoesNotContain(tokens, t => t.Kind == JsonTokenKind.Literal);

        var raw = JsonHighlighter.Tokenize(json);
        for (var i = 1; i < raw.Count; i++)
            Assert.True(raw[i].Start >= raw[i - 1].Start + raw[i - 1].Length, "tokens must not overlap");
    }

    [Theory]
    [InlineData("  {\"a\":1}", true)]
    [InlineData("\r\n[1,2]", true)]
    [InlineData("hello", false)]
    [InlineData("<a/>", false)]
    [InlineData("", false)]
    public void Detects_json_like_text(string text, bool expected) =>
        Assert.Equal(expected, JsonHighlighter.LooksLikeJson(text));
}
