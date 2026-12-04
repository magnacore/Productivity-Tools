using Xunit;

/// Tests for reading ollama's error replies.
///
/// ollama answers a refusal in two shapes depending on the route, and all three
/// programs that use it show whatever this extracts as the reason a file failed. A
/// reason that comes out as raw JSON, or as nothing, leaves the user guessing why.
public class OllamaTests
{
    [Fact]
    public void ReadsTheNativeShape()
        => Assert.Equal("model 'x' not found",
                        Ollama.ErrorMessage("""{"error":"model 'x' not found"}"""));

    [Fact]
    public void ReadsTheOpenAiShape()
        => Assert.Equal("model \"x\" not found, try pulling it first",
                        Ollama.ErrorMessage(
                            """{"error":{"message":"model \"x\" not found, try pulling it first","type":"not_found_error"}}"""));

    [Fact]
    public void ShowsAnErrorObjectWithoutAMessageWhole()
        => Assert.Equal("""{"code":500}""", Ollama.ErrorMessage("""{"error":{"code":500}}"""));

    [Fact]
    public void ShowsTextThatIsNotJsonAsItIs()
        => Assert.Equal("502 Bad Gateway", Ollama.ErrorMessage("502 Bad Gateway"));

    [Fact]
    public void ShortensALongReplyThatIsNotJson()
    {
        string message = Ollama.ErrorMessage(new string('x', 500));

        Assert.Equal(203, message.Length);
        Assert.EndsWith("...", message, StringComparison.Ordinal);
    }

    [Fact]
    public void ShowsJsonWithoutAnErrorAsItIs()
        => Assert.Equal("""{"done":true}""", Ollama.ErrorMessage("""{"done":true}"""));

    [Fact]
    public void ToleratesJsonThatIsNotAnObject()
        => Assert.Equal("[1,2]", Ollama.ErrorMessage("[1,2]"));
}
