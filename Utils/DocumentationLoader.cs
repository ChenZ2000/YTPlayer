using System;
using System.IO;
using System.Text;

namespace YTPlayer.Utils
{
    internal static class DocumentationLoader
    {
        public static string ReadMarkdown(string document)
        {
            if (string.IsNullOrWhiteSpace(document))
                throw new ArgumentException(L.T("The resource path cannot be empty."), nameof(document));

            string? Read(string locale)
            {
                string name = L.ResourcePrefix + locale + "." + document;
                using var stream = typeof(DocumentationLoader).Assembly.GetManifestResourceStream(name);
                if (stream == null) return null;
                using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                string markdown = reader.ReadToEnd();
                return string.IsNullOrWhiteSpace(markdown) ? null : markdown;
            }

            var language = L.Language;
            return Read(language) ?? (language == L.DefaultLanguage ? null : Read(L.DefaultLanguage))
                ?? throw new InvalidOperationException(L.F($"Document resource {document} not found."));
        }
    }
}
