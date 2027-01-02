using System.Reflection;
using Xunit;

namespace S7CommPlus;

public class PublicApiTest {
    private static readonly Type[] Exported = typeof(S7CommPlusClient).Assembly.GetExportedTypes();

    /// <summary>A type that becomes public by accident is a promise nobody meant to make.</summary>
    [Fact]
    public void OnlyTheClientAndItsTypesArePublic() {
        TestAssert.Lines([
            "Alarm", "AlarmClass", "AlarmDisplay", "AlarmNotification", "AlarmState", "AlarmSubscriptionOptions", "AlarmTexts",
            "ArrayDimension", "BlockProperties", "BlockType", "BlockWatchResult", "Comments", "CommunicationLimits", "ConfiguredAlarm",
            "ConnectionType", "CpuIdentification", "CpuState", "CycleTime", "DataBlockSnapshot", "DbRange", "DbWrite", "DeviceInfo",
            "LostSubscription", "MemoryArea", "MemoryUsage", "NetworkParameters", "OmsVersion", "PlcArea", "ProgramBlock", "ProgramObject",
            "ProgramStructure", "ProtectionLevel", "ResubscribeResult", "S7CommPlusAuthenticationException", "S7CommPlusClient",
            "S7CommPlusClientOptions", "S7CommPlusConnectionLostException", "S7CommPlusException", "S7CommPlusIntegrityException",
            "S7CommPlusItemError", "S7CommPlusLogging", "S7CommPlusReturnValueException", "S7CommPlusSubscriptionsInterruptedException",
            "S7CommPlusTimeoutException", "S7CommPlusUnknownTagException", "S7CommPlusWriteException",
            "S7CommPlusWriteInterruptedException", "StoredTrace", "SubscriptionDiagnostics", "SubscriptionItem",
            "SubscriptionNotification", "SubscriptionOptions", "SymbolicItem", "SymbolicWrite", "Tag", "TagTable", "TextList",
            "TextLists", "TlsOptions", "Trace", "TraceJob", "WatchPoint", "WireDataType",
        ], Exported.Select(type => type.Name).Order(StringComparer.Ordinal), "public types");
        Assert.All(Exported, type => Assert.Equal("S7CommPlus", type.Namespace));
    }

    /// <summary>Every method that returns a task ends in Async and can be canceled.</summary>
    [Fact]
    public void EveryAsyncMethodTakesACancellationToken() {
        foreach (MethodInfo method in typeof(S7CommPlusClient).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)) {
            bool isAsync = typeof(Task).IsAssignableFrom(method.ReturnType) || method.ReturnType.Name.StartsWith("IAsyncEnumerable");
            Assert.Equal(isAsync || method.Name == "DisposeAsync", method.Name.EndsWith("Async"));
            Assert.True(!isAsync || method.GetParameters().LastOrDefault() is {HasDefaultValue: true} last
                    && last.ParameterType == typeof(CancellationToken), method.Name);
        }
    }

    /// <summary>What a caller must be able to tell apart from an input or output error of its own.</summary>
    [Fact]
    public void ExceptionsShareOneBase() {
        Assert.Equal(typeof(Exception), typeof(S7CommPlusException).BaseType);
        Assert.All(Exported.Where(typeof(Exception).IsAssignableFrom), type => Assert.True(typeof(S7CommPlusException).IsAssignableFrom(type)));
    }
}
