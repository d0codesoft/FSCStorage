// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using System.Globalization;

namespace scp.filestorage.Common
{
    /// <summary>Converts typed settings to and from culture-invariant metadata values.</summary>
    public static class SystemSettingValueConverter
    {
        /// <summary>Parses a setting into its requested type using invariant formats where applicable.</summary>
        /// <param name="value">Persisted text representing the configured value.</param>
        /// <param name="targetType">Runtime type into which the setting text should be parsed.</param>
        /// <returns>Setting value converted to the requested runtime type.</returns>
        public static object? ConvertTo(string value, Type targetType)
        {
            var nullableType = Nullable.GetUnderlyingType(targetType);
            var realType = nullableType ?? targetType;

            if (realType == typeof(string))
                return value;

            if (realType == typeof(int))
                return int.Parse(value, CultureInfo.InvariantCulture);

            if (realType == typeof(long))
                return long.Parse(value, CultureInfo.InvariantCulture);

            if (realType == typeof(decimal))
                return decimal.Parse(value, CultureInfo.InvariantCulture);

            if (realType == typeof(double))
                return double.Parse(value, CultureInfo.InvariantCulture);

            if (realType == typeof(float))
                return float.Parse(value, CultureInfo.InvariantCulture);

            if (realType == typeof(bool))
                return bool.Parse(value);

            if (realType == typeof(Guid))
                return Guid.Parse(value);

            if (realType == typeof(DateTime))
                return DateTime.Parse(
                    value,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);

            if (realType == typeof(DateTimeOffset))
                return DateTimeOffset.Parse(value, CultureInfo.InvariantCulture);

            if (realType.IsEnum)
                return Enum.Parse(realType, value, ignoreCase: true);

            return System.Convert.ChangeType(value, realType, CultureInfo.InvariantCulture);
        }

        /// <summary>Formats a setting value for persistence, using round-trip UTC text for date values.</summary>
        /// <param name="value">Typed setting value to serialize, or null to preserve absence.</param>
        /// <typeparam name="T">Compile-time type of the setting value to serialize.</typeparam>
        /// <returns>Invariant representation for persistence, or null when the supplied value is null.</returns>
        public static string? ConvertFrom<T>(T? value)
        {
            if (value is null)
                return null;

            var type = value.GetType();

            if (type.IsEnum)
                return value.ToString();

            return value switch
            {
                DateTime dateTime => dateTime.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
                DateTimeOffset dateTimeOffset => dateTimeOffset.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
                IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
                _ => value.ToString()
            };
        }

        /// <summary>Maps the setting type to the type label used in persisted metadata.</summary>
        /// <param name="type">Runtime type whose storage label is required.</param>
        /// <returns>Persisted type label for the non-nullable form of the type.</returns>
        public static string GetValueTypeName(Type type)
        {
            var realType = Nullable.GetUnderlyingType(type) ?? type;

            if (realType.IsEnum)
                return $"enum:{realType.FullName}";

            if (realType == typeof(string)) return "string";
            if (realType == typeof(int)) return "int";
            if (realType == typeof(long)) return "long";
            if (realType == typeof(decimal)) return "decimal";
            if (realType == typeof(double)) return "double";
            if (realType == typeof(float)) return "float";
            if (realType == typeof(bool)) return "bool";
            if (realType == typeof(Guid)) return "guid";
            if (realType == typeof(DateTime)) return "datetime";
            if (realType == typeof(DateTimeOffset)) return "datetimeoffset";

            return realType.FullName ?? realType.Name;
        }
    }
}
