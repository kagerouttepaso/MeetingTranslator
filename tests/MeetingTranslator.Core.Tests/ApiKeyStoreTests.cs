using System.Text;
using MeetingTranslator.Core;

namespace MeetingTranslator.Core.Tests;

public class ApiKeyStoreTests
{
    [Fact]
    public void WindowsUserCanSaveReadReplaceAndDeleteAnEncryptedKey()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var directory = Directory.CreateTempSubdirectory("MeetingTranslator-key-test-");
        var path = Path.Combine(directory.FullName, "key.dpapi");
        try
        {
            const string key = "test-api-key-for-dpapi-roundtrip";
            var store = new ApiKeyStore(path);
            Assert.Null(store.Load());

            store.Save(key);
            Assert.Equal(key, store.Load());
            Assert.True(File.ReadAllBytes(path).AsSpan().IndexOf(Encoding.UTF8.GetBytes(key)) < 0);

            const string replacement = "replacement-test-api-key";
            store.Save(replacement);
            Assert.Equal(replacement, store.Load());

            store.Delete();
            Assert.Null(store.Load());
        }
        finally
        {
            File.Delete(path);
            directory.Delete();
        }
    }
}
