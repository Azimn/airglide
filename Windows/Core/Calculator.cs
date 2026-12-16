using System.Globalization;

namespace Airglide;

/// Whole-number arithmetic with the usual precedence. The Windows half in Calculator.cs
/// presses the same keys in the Calculator app.
static partial class Calculator
{
    public static string Evaluate(string input)
    {
        string expression = Tools.Expression(input);
        return $"{expression} = {Format(Value(expression))}";
    }

    internal static decimal Value(string expression)
    {
        try
        {
            var values = Regex.Split(expression, "[^0-9]").Where(digits => digits.Length > 0).Select(digits =>
                decimal.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out decimal number)
                    ? number : throw new UserIssue("Invalid number.")).ToList();
            if (values.Count == 0) throw new UserIssue("Enter a calculation.");
            decimal term = values[0], total = 0;
            var operators = expression.Where(c => !char.IsDigit(c)).ToList();
            for (int i = 0; i < operators.Count && i + 1 < values.Count; i++)
            {
                decimal value = values[i + 1];
                switch (operators[i])
                {
                    case '*': term *= value; break;
                    case '/':
                        if (value == 0) throw new UserIssue("Cannot divide by zero.");
                        term /= value;
                        break;
                    default:
                        total += term;
                        term = operators[i] == '-' ? -value : value;
                        break;
                }
            }
            return total + term;
        }
        catch (OverflowException) { throw new UserIssue("Invalid number."); }
    }

    /// Writes 5 instead of 5.0 after a division that came out even.
    internal static string Format(decimal value) =>
        (value / 1.0000000000000000000000000000m).ToString(CultureInfo.InvariantCulture);
}
