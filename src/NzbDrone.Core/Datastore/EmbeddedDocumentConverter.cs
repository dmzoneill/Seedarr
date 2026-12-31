using System;
using System.Collections.Generic;
using System.Data;
using System.Text.Json;
using Dapper;

namespace NzbDrone.Core.Datastore;

public class EmbeddedDocumentConverter<T> : SqlMapper.TypeHandler<T>
{
    public override void SetValue(IDbDataParameter parameter, T value)
    {
        parameter.Value = JsonSerializer.Serialize(value ?? CreateFallback(), EmbeddedDocumentConverterShared.Options);
    }

    public override T Parse(object value)
    {
        if (value is T typedValue)
        {
            return typedValue;
        }

        if (value == null || value is DBNull)
        {
            return CreateFallback();
        }

        if (value is not string json || string.IsNullOrWhiteSpace(json))
        {
            return CreateFallback();
        }

        try
        {
            var result = JsonSerializer.Deserialize<T>(json, EmbeddedDocumentConverterShared.Options);
            return result ?? CreateFallback();
        }
        catch (Exception ex)
        {
            EmbeddedDocumentConverterShared.Logger.Warn(
                ex, "Failed to deserialize embedded {0} document from database value: {1}", typeof(T).Name, json);
            return CreateFallback();
        }
    }

    private static T CreateFallback()
    {
        if (typeof(T) == typeof(List<int>))
        {
            return (T)(object)new List<int>();
        }

        if (typeof(T) == typeof(List<string>))
        {
            return (T)(object)new List<string>();
        }

        try
        {
            return Activator.CreateInstance<T>() ?? default!;
        }
        catch
        {
            return default!;
        }
    }
}
