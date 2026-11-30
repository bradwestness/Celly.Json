using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq.Expressions;
using Celly.Ast;

namespace Celly.Json.Query;

/// <summary>
/// Scalar type coercion, operand alignment, and constant conversion helpers for
/// <see cref="CelLinqExpressionTranslator"/>.
/// </summary>
[RequiresUnreferencedCode(CelLinqExpressionTranslator.AotMessage)]
[RequiresDynamicCode(CelLinqExpressionTranslator.AotMessage)]
internal static class CelLinqScalarCoercer
{
    public static (Expression Left, Expression Right) AlignTypes(Expression left, Expression right)
    {
        if (left.Type == right.Type)
        {
            return (left, right);
        }

        if (right is ConstantExpression { Value: null })
        {
            return (left, Expression.Constant(null, left.Type));
        }

        if (left is ConstantExpression { Value: null })
        {
            return (Expression.Constant(null, right.Type), right);
        }

        // Prefer converting a constant literal to match the property's exact CLR type (keeps EF Core SQL index-friendly)
        if (right is ConstantExpression rc)
        {
            return (left, Expression.Constant(ConvertValue(rc.Value, left.Type), left.Type));
        }

        if (left is ConstantExpression lc)
        {
            return (Expression.Constant(ConvertValue(lc.Value, right.Type), right.Type), right);
        }

        // Lift non-nullable T to Nullable<T> if the other side is Nullable<T>
        if (Nullable.GetUnderlyingType(left.Type) == right.Type)
        {
            return (left, Expression.Convert(right, left.Type));
        }

        if (Nullable.GetUnderlyingType(right.Type) == left.Type)
        {
            return (Expression.Convert(left, right.Type), right);
        }

        // Numeric widening (e.g. int + long, int + double, int + decimal)
        Type promoted = PromoteNumericType(left.Type, right.Type);
        return (ConvertToTargetType(left, promoted), ConvertToTargetType(right, promoted));
    }

    public static Expression ConvertToTargetType(Expression expr, Type targetType)
    {
        if (expr.Type == targetType)
        {
            return expr;
        }

        if (expr is ConstantExpression c)
        {
            return Expression.Constant(ConvertValue(c.Value, targetType), targetType);
        }

        return Expression.Convert(expr, targetType);
    }

    public static object? ExtractConstantObject(CelConstant c) => c.Kind switch
    {
        ConstantKind.Null => null,
        ConstantKind.Bool => c.BoolValue,
        ConstantKind.Int => c.IntValue,
        ConstantKind.Uint => c.UintValue,
        ConstantKind.Double => c.DoubleValue,
        ConstantKind.String => c.StringValue,
        _ => throw new CelQueryTranslationException($"Unsupported constant kind '{c.Kind}'."),
    };

    public static object? ConvertValue(object? value, Type targetType)
    {
        if (value is null)
        {
            return null;
        }

        Type nonNullTarget = Nullable.GetUnderlyingType(targetType) ?? targetType;
        if (value.GetType() == nonNullTarget)
        {
            return value;
        }

        if (nonNullTarget.IsEnum)
        {
            return ConvertEnum(value, nonNullTarget);
        }

        if (nonNullTarget == typeof(Guid))
        {
            return value is string guidStr && Guid.TryParse(guidStr, out Guid guid)
                ? guid
                : throw new CelQueryTranslationException($"Cannot convert value '{value}' to Guid.");
        }

        if (nonNullTarget == typeof(DateTimeOffset))
        {
            return ConvertDateTimeOffset(value);
        }

        if (nonNullTarget == typeof(DateTime))
        {
            return ConvertDateTime(value);
        }

        if (nonNullTarget == typeof(DateOnly))
        {
            return value is string dateStr && DateOnly.TryParse(dateStr, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly date)
                ? date
                : throw new CelQueryTranslationException($"Cannot convert value '{value}' to DateOnly.");
        }

        if (nonNullTarget == typeof(TimeOnly))
        {
            return value is string timeStr && TimeOnly.TryParse(timeStr, CultureInfo.InvariantCulture, DateTimeStyles.None, out TimeOnly time)
                ? time
                : throw new CelQueryTranslationException($"Cannot convert value '{value}' to TimeOnly.");
        }

        return ConvertPrimitive(value, nonNullTarget);
    }

    private static object ConvertEnum(object value, Type enumType)
    {
        if (value is string enumStr)
        {
            if (Enum.TryParse(enumType, enumStr, ignoreCase: true, out object? parsed))
            {
                return parsed;
            }

            throw new CelQueryTranslationException($"Cannot convert string '{enumStr}' to enum '{enumType.Name}'.");
        }

        Type underlying = Enum.GetUnderlyingType(enumType);
        try
        {
            object numeric = Convert.ChangeType(value, underlying, CultureInfo.InvariantCulture);
            return Enum.ToObject(enumType, numeric);
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException)
        {
            throw new CelQueryTranslationException($"Cannot convert value '{value}' to enum '{enumType.Name}'.", ex);
        }
    }

    private static DateTimeOffset ConvertDateTimeOffset(object value)
    {
        if (value is DateTime dt)
        {
            return new DateTimeOffset(dt);
        }

        if (value is string dtoStr && DateTimeOffset.TryParse(
                dtoStr,
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind | DateTimeStyles.AssumeUniversal,
                out DateTimeOffset dto))
        {
            return dto;
        }

        throw new CelQueryTranslationException($"Cannot convert value '{value}' to DateTimeOffset.");
    }

    private static DateTime ConvertDateTime(object value)
    {
        if (value is DateTimeOffset dto)
        {
            return dto.UtcDateTime;
        }

        if (value is string dtStr && DateTime.TryParse(
                dtStr,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal,
                out DateTime dt))
        {
            return dt;
        }

        throw new CelQueryTranslationException($"Cannot convert value '{value}' to DateTime.");
    }

    private static object ConvertPrimitive(object value, Type nonNullTarget)
    {
        try
        {
            return Convert.ChangeType(value, nonNullTarget, CultureInfo.InvariantCulture);
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException)
        {
            throw new CelQueryTranslationException($"Cannot convert value '{value}' to '{nonNullTarget.Name}'.", ex);
        }
    }

    private static Type PromoteNumericType(Type a, Type b)
    {
        bool isNullable = Nullable.GetUnderlyingType(a) is not null || Nullable.GetUnderlyingType(b) is not null;
        Type ua = Nullable.GetUnderlyingType(a) ?? a;
        Type ub = Nullable.GetUnderlyingType(b) ?? b;

        Type core = (ua == typeof(decimal) || ub == typeof(decimal)) ? typeof(decimal)
            : (ua == typeof(double) || ub == typeof(double)) ? typeof(double)
            : (ua == typeof(float) || ub == typeof(float)) ? typeof(float)
            : (ua == typeof(long) || ub == typeof(long)) ? typeof(long)
            : typeof(int);

        return isNullable ? typeof(Nullable<>).MakeGenericType(core) : core;
    }
}
