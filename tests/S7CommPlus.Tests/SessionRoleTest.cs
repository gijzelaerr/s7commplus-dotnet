using Xunit;

namespace S7CommPlus;

/// <summary>ServerSession.Role (attribute 299) in the CreateObject request (gijzelaerr/s7commplus-python#11).</summary>
public class SessionRoleTest {
    /// <summary>The start of attribute 300, which the role stands before.</summary>
    private const string After = "a3822c001280c3c901";

    private static string Request(uint? role) => Convert.ToHexString(Requests.CreateObjectPayload(role)).ToLowerInvariant();

    [Fact]
    public void SendsNoRoleByDefault() {
        Assert.Null(new S7CommPlusClientOptions().SessionRole);
        Assert.DoesNotContain("a3822b", Request(null));
        Assert.Contains(After, Request(null));
    }

    [Theory]
    [InlineData(2u, "a3822b000402")]
    [InlineData(uint.MaxValue, "a3822b00048fffffff7f")]
    public void SendsTheRoleAskedFor(uint role, string attribute) => Assert.Contains(attribute + After, Request(role));
}
