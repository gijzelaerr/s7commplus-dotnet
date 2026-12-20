using System.Text;

namespace S7CommPlus;

/// <summary>Files under <c>Resources/</c>, copied next to the test assembly.</summary>
internal static class TestSupport
{
    public static string ResourcePath(string name) => Path.Combine(AppContext.BaseDirectory, "Resources", name);

    public static string ReadText(string name) => File.ReadAllText(ResourcePath(name), Encoding.UTF8);

    public static byte[] Unhex(string hex) => ByteWriter.Unhex(hex) ?? throw new ArgumentException("bad hex: " + hex);

    /// <summary>The repository root (the folder that holds <c>CORPUS_PIN</c>).</summary>
    public static string RepositoryRoot()
    {
        string? dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "CORPUS_PIN")))
        {
            dir = Path.GetDirectoryName(dir);
        }
        return dir ?? throw new InvalidOperationException("repository root not found");
    }
}

internal static class TestAssert
{
    /// <summary>Assert.Equal with a message, as JUnit's assertEquals(expected, actual, message).</summary>
    public static void Equal<T>(T expected, T actual, string message)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new Xunit.Sdk.XunitException(message + ": expected " + expected + ", got " + actual);
        }
    }

    public static void Equal(byte[] expected, byte[] actual, string message)
    {
        if (!expected.AsSpan().SequenceEqual(actual))
        {
            throw new Xunit.Sdk.XunitException(message + ": expected " + ByteWriter.Hex(expected) + ", got " + ByteWriter.Hex(actual));
        }
    }

    /// <summary>Equal line lists, the label and both lists in the failure message.</summary>
    public static void Lines(IEnumerable<string> expected, IEnumerable<string> actual, string label)
    {
        List<string> e = expected.ToList();
        List<string> a = actual.ToList();
        Xunit.Assert.True(e.SequenceEqual(a), label + "\nexpected:\n" + string.Join("\n", e) + "\nactual:\n" + string.Join("\n", a));
    }
}
