using System.IO;
using System.IO.Compression;
using System.Xml;

namespace FluxxField.DefLoadCache
{
    /// <summary>
    /// XmlDocument &lt;-&gt; gzipped binary-XML byte stream. Binary XML keeps the
    /// same infoset semantics as text XML but avoids the expensive UTF-8 text
    /// parse on cache-hit launches.
    ///
    /// No mod-attribution processing — that lives in ModAttributionTagger.
    /// </summary>
    internal static class CacheFormat
    {
        public static byte[] Serialize(XmlDocument doc)
        {
            using (var ms = new MemoryStream())
            {
                using (var gz = new GZipStream(ms, CompressionLevel.Fastest, leaveOpen: true))
                using (var writer = XmlDictionaryWriter.CreateBinaryWriter(gz))
                {
                    doc.Save(writer);
                    writer.Flush();
                }
                return ms.ToArray();
            }
        }

        public static void LoadInto(XmlDocument doc, Stream stream)
        {
            using (var reader = XmlDictionaryReader.CreateBinaryReader(stream, XmlDictionaryReaderQuotas.Max))
            {
                doc.Load(reader);
            }
        }
    }
}
