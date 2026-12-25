using System.Collections.Generic;
using System.Xml;
using System.Xml.Schema;
using System.Xml.Serialization;

namespace JellyfinDiscordAuth;

/// <summary>
/// XML-serializable generic dictionary used for the persisted Discord user links.
/// </summary>
/// <typeparam name="TKey">The key type.</typeparam>
/// <typeparam name="TValue">The value type.</typeparam>
[XmlRoot("dictionary")]
public class SerializableDictionary<TKey, TValue> : Dictionary<TKey, TValue>, IXmlSerializable
    where TKey : notnull
{
    /// <summary>Initializes a new instance of the <see cref="SerializableDictionary{TKey, TValue}"/> class.</summary>
    public SerializableDictionary()
    {
    }

    /// <summary>Initializes a new instance of the <see cref="SerializableDictionary{TKey, TValue}"/> class.</summary>
    /// <param name="dictionary">Dictionary to copy from.</param>
    public SerializableDictionary(IDictionary<TKey, TValue> dictionary)
        : base(dictionary)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="SerializableDictionary{TKey, TValue}"/> class.</summary>
    /// <param name="dictionary">Dictionary to copy from.</param>
    /// <param name="comparer">Equality comparer for keys.</param>
    public SerializableDictionary(IDictionary<TKey, TValue> dictionary, IEqualityComparer<TKey> comparer)
        : base(dictionary, comparer)
    {
    }

    /// <inheritdoc />
    public XmlSchema? GetSchema() => null;

    /// <inheritdoc />
    public void ReadXml(XmlReader reader)
    {
        var keySerializer = new XmlSerializer(typeof(TKey));
        var valueSerializer = new XmlSerializer(typeof(TValue));

        var wasEmpty = reader.IsEmptyElement;
        reader.Read();
        if (wasEmpty)
        {
            return;
        }

        while (reader.NodeType != XmlNodeType.EndElement)
        {
            reader.ReadStartElement("item");
            reader.ReadStartElement("key");
            var key = (TKey)keySerializer.Deserialize(reader)!;
            reader.ReadEndElement();
            reader.ReadStartElement("value");
            var value = (TValue)valueSerializer.Deserialize(reader)!;
            reader.ReadEndElement();
            Add(key, value);
            reader.ReadEndElement();
            reader.MoveToContent();
        }

        reader.ReadEndElement();
    }

    /// <inheritdoc />
    public void WriteXml(XmlWriter writer)
    {
        var keySerializer = new XmlSerializer(typeof(TKey));
        var valueSerializer = new XmlSerializer(typeof(TValue));

        foreach (var key in Keys)
        {
            writer.WriteStartElement("item");
            writer.WriteStartElement("key");
            keySerializer.Serialize(writer, key);
            writer.WriteEndElement();
            writer.WriteStartElement("value");
            valueSerializer.Serialize(writer, this[key]);
            writer.WriteEndElement();
            writer.WriteEndElement();
        }
    }
}
