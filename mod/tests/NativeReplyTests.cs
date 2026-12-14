using System.IO;
using System.Reflection;
using Xunit;

public class NativeReplyTests
{
    [Theory]
    [InlineData("{\"ok\":true, \"dataDir\" : \"D:\\\\玉简\\\\\\u6570\\u636e\"}", @"D:\玉简\数据")]
    [InlineData("{\"dataDir\":\"a\\\"b\\/c\", \"already_running\":true}", "a\"b/c")]
    [InlineData("{\"ok\":false,\"dataDir\":\"a\"}", null)]
    [InlineData("{\"dataDir\":\"broken\\u123\"}", null)]
    [InlineData("{\"dataDir\":\"broken\\q\"}", null)]
    [InlineData("{\"ok\":true}", null)]
    [InlineData(null, null)]
    public void ParseActualPluginReply(string json, string expected)
    {
        var file = Path.GetFullPath(Path.Combine(System.AppContext.BaseDirectory, "../../../../plugins/DrawPredict.dll"));
        var parser = Assembly.LoadFile(file).GetType("YxDrawPredict.NativeReply", true);
        var method = parser.GetMethod("DataDir", BindingFlags.Static | BindingFlags.NonPublic);
        Assert.Equal(expected, (string)method.Invoke(null, new object[] {json}));
    }
}
