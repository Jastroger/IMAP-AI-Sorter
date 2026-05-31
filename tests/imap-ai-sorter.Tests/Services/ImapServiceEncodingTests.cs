using System.Runtime.CompilerServices;
using System.Text;
using imap_ai_sorter.Services;

namespace imap_ai_sorter.Tests.Services;

public sealed class ImapServiceEncodingTests
{
    [Fact]
    public void ImapService_RegistersLegacyCodePageProvider()
    {
        RuntimeHelpers.RunClassConstructor(typeof(ImapService).TypeHandle);

        var encoding = Encoding.GetEncoding(10000);

        Assert.Equal(10000, encoding.CodePage);
    }
}
