using System.Text;

namespace S7CommPlus;

/// <summary>Java's <c>StringJoiner</c>.</summary>
internal sealed class StringJoiner
{
    private readonly string delimiter;
    private readonly string prefix;
    private readonly string suffix;
    private StringBuilder? value;

    public StringJoiner(string delimiter) : this(delimiter, "", "")
    {
    }

    public StringJoiner(string delimiter, string prefix, string suffix)
    {
        this.delimiter = delimiter;
        this.prefix = prefix;
        this.suffix = suffix;
    }

    public StringJoiner Add(object? item)
    {
        if (value == null)
        {
            value = new StringBuilder(prefix);
        }
        else
        {
            value.Append(delimiter);
        }
        value.Append(J.ValueOf(item));
        return this;
    }

    public int Length => value == null ? prefix.Length + suffix.Length : value.Length + suffix.Length;

    public override string ToString() => value == null ? prefix + suffix : value + suffix;
}
