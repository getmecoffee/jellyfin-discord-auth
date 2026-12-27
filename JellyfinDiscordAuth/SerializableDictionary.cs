using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Xml;
using System.Xml.Schema;
using System.Xml.Serialization;

namespace JellyfinDiscordAuth;

/// <summary>
/// Thread-safe, XML-serializable dictionary used for the persisted Discord user links.
/// </summary>
/// <typeparam name="TKey">The key type.</typeparam>
/// <typeparam name="TValue">The value type.</typeparam>
[XmlRoot("dictionary")]
public class SerializableDictionary<TKey, TValue> : IDictionary<TKey, TValue>, IXmlSerializable
    where TKey : notnull
{
    private readonly Dictionary<TKey, TValue> _dictionary;
    private readonly object _syncRoot = new();

    /// <summary>Initializes a new instance of the <see cref="SerializableDictionary{TKey,TValue}"/> class.</summary>
    public SerializableDictionary()
    {
        _dictionary = new Dictionary<TKey, TValue>();
    }

    /// <summary>Initializes a new instance of the <see cref="SerializableDictionary{TKey,TValue}"/> class.</summary>
    /// <param name="dictionary">Dictionary to copy from.</param>
    public SerializableDictionary(IDictionary<TKey, TValue> dictionary)
    {
        _dictionary = new Dictionary<TKey, TValue>(dictionary);
    }

    /// <summary>Initializes a new instance of the <see cref="SerializableDictionary{TKey,TValue}"/> class.</summary>
    /// <param name="dictionary">Dictionary to copy from.</param>
    /// <param name="comparer">Equality comparer for keys.</param>
    public SerializableDictionary(IDictionary<TKey, TValue> dictionary, IEqualityComparer<TKey> comparer)
    {
        _dictionary = new Dictionary<TKey, TValue>(dictionary, comparer);
    }

    /// <inheritdoc />
    public TValue this[TKey key]
    {
        get
        {
            lock (_syncRoot)
            {
                return _dictionary[key];
            }
        }
        set
        {
            lock (_syncRoot)
            {
                _dictionary[key] = value;
            }
        }
    }

    /// <inheritdoc />
    public ICollection<TKey> Keys
    {
        get
        {
            lock (_syncRoot)
            {
                return _dictionary.Keys.ToList();
            }
        }
    }

    /// <inheritdoc />
    public ICollection<TValue> Values
    {
        get
        {
            lock (_syncRoot)
            {
                return _dictionary.Values.ToList();
            }
        }
    }

    /// <inheritdoc />
    public int Count
    {
        get
        {
            lock (_syncRoot)
            {
                return _dictionary.Count;
            }
        }
    }

    /// <inheritdoc />
    public bool IsReadOnly => false;

    /// <inheritdoc />
    public void Add(TKey key, TValue value)
    {
        lock (_syncRoot)
        {
            _dictionary.Add(key, value);
        }
    }

    /// <inheritdoc />
    public bool ContainsKey(TKey key)
    {
        lock (_syncRoot)
        {
            return _dictionary.ContainsKey(key);
        }
    }

    /// <inheritdoc />
    public bool Remove(TKey key)
    {
        lock (_syncRoot)
        {
            return _dictionary.Remove(key);
        }
    }

    /// <inheritdoc />
    public void Clear()
    {
        lock (_syncRoot)
        {
            _dictionary.Clear();
        }
    }

    /// <inheritdoc />
    public bool TryGetValue(TKey key, out TValue value)
    {
        lock (_syncRoot)
        {
            return _dictionary.TryGetValue(key, out value!);
        }
    }

    /// <inheritdoc />
    public void Add(KeyValuePair<TKey, TValue> item) => Add(item.Key, item.Value);

    /// <inheritdoc />
    public bool Contains(KeyValuePair<TKey, TValue> item)
    {
        lock (_syncRoot)
        {
            return ((ICollection<KeyValuePair<TKey, TValue>>)_dictionary).Contains(item);
        }
    }

    /// <inheritdoc />
    public void CopyTo(KeyValuePair<TKey, TValue>[] array, int arrayIndex)
    {
        lock (_syncRoot)
        {
            ((ICollection<KeyValuePair<TKey, TValue>>)_dictionary).CopyTo(array, arrayIndex);
        }
    }

    /// <inheritdoc />
    public bool Remove(KeyValuePair<TKey, TValue> item)
    {
        lock (_syncRoot)
        {
            return ((ICollection<KeyValuePair<TKey, TValue>>)_dictionary).Remove(item);
        }
    }

    /// <inheritdoc />
    public IEnumerator<KeyValuePair<TKey, TValue>> GetEnumerator()
    {
        lock (_syncRoot)
        {
            return _dictionary.ToList().GetEnumerator();
        }
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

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

        lock (_syncRoot)
        {
            foreach (var pair in _dictionary)
            {
                writer.WriteStartElement("item");
                writer.WriteStartElement("key");
                keySerializer.Serialize(writer, pair.Key);
                writer.WriteEndElement();
                writer.WriteStartElement("value");
                valueSerializer.Serialize(writer, pair.Value);
                writer.WriteEndElement();
                writer.WriteEndElement();
            }
        }
    }
}
