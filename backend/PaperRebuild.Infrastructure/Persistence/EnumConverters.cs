using System.Text;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace PaperRebuild.Infrastructure.Persistence;

public sealed class SnakeCaseEnumConverter<TEnum>() : ValueConverter<TEnum, string>(
    v => ToSnakeCase(v.ToString()),
    v => ParseSnakeCase(v))
    where TEnum : struct, Enum
{
    private static string ToSnakeCase(string name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return name;
        }

        var sb = new StringBuilder(name.Length + 4);
        for (var i = 0; i < name.Length; i++)
        {
            var c = name[i];
            if (char.IsUpper(c) && i > 0)
            {
                sb.Append('_');
            }
            sb.Append(char.ToLowerInvariant(c));
        }

        return sb.ToString();
    }

    private static TEnum ParseSnakeCase(string value)
    {
        var pascal = string.Concat(
            value.Split('_', StringSplitOptions.RemoveEmptyEntries)
                .Select(part => char.ToUpperInvariant(part[0]) + part[1..].ToLowerInvariant()));

        return Enum.Parse<TEnum>(pascal, ignoreCase: true);
    }
}
