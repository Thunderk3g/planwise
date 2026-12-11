using System.Globalization;
using Planwise.Http;

namespace Planwise.Tests;

/// <summary>
/// Query and body values are read as the Python API read them. The table is what Pydantic
/// answered for each text: the value it made of it, or the problem it reported.
/// </summary>
public class InputsTests
{
    public static readonly object[][] Cases =
    [
        ["uuid", "zzz", false, "Input should be a valid UUID, invalid character: found `z` at 0"],
        ["uuid", "", false, "Input should be a valid UUID, invalid length: found 0"],
        ["uuid", "123", false, "Input should be a valid UUID, invalid length: found 3"],
        ["uuid", "abc", false, "Input should be a valid UUID, invalid length: found 3"],
        ["uuid", "gggggggggggggggggggggggggggggggg", false, "Input should be a valid UUID, invalid character: found `g` at 0"],
        ["uuid", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", false, "Input should be a valid UUID, invalid length: found 31"],
        ["uuid", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", false, "Input should be a valid UUID, invalid length: found 33"],
        ["uuid", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", true, "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"],
        ["uuid", "12345678-1234-1234-1234-123456789012", true, "12345678-1234-1234-1234-123456789012"],
        ["uuid", "12345678-1234-1234-1234-12345678901", false, "Input should be a valid UUID, invalid group length in group 4: expected 12, found 11"],
        ["uuid", "12345678-1234-1234-1234-1234567890123", false, "Input should be a valid UUID, invalid group length in group 4: expected 12, found 13"],
        ["uuid", "1234567-1234-1234-1234-123456789012", false, "Input should be a valid UUID, invalid group length in group 0: expected 8, found 7"],
        ["uuid", "12345678-123-1234-1234-123456789012", false, "Input should be a valid UUID, invalid group length in group 1: expected 4, found 3"],
        ["uuid", "12345678-1234-1234-123456789012", false, "Input should be a valid UUID, invalid group count: expected 5, found 4"],
        ["uuid", "1-2", false, "Input should be a valid UUID, invalid group count: expected 5, found 2"],
        ["uuid", "1-2-3-4-5", false, "Input should be a valid UUID, invalid group length in group 0: expected 8, found 1"],
        ["uuid", "1-2-3-4-5-6", false, "Input should be a valid UUID, invalid group count: expected 5, found 6"],
        ["uuid", "{12345678-1234-1234-1234-123456789012}", true, "12345678-1234-1234-1234-123456789012"],
        ["uuid", "urn:uuid:12345678-1234-1234-1234-123456789012", true, "12345678-1234-1234-1234-123456789012"],
        ["uuid", "urn:uuid:zz", false, "Input should be a valid UUID, invalid character: found `z` at 9"],
        ["uuid", "{zz}", false, "Input should be a valid UUID, invalid character: found `z` at 1"],
        ["uuid", "\u00e9", false, "Input should be a valid UUID, invalid character: found `\u00e9` at 0"],
        ["uuid", "a\u00e9", false, "Input should be a valid UUID, invalid character: found `\u00e9` at 1"],
        ["uuid", " 12345678-1234-1234-1234-123456789012", false, "Input should be a valid UUID, invalid character: found ` ` at 0"],
        ["uuid", "12345678-1234-1234-1234-123456789012 ", false, "Input should be a valid UUID, invalid character: found ` ` at 36"],
        ["uuid", "12345678123412341234123456789012", true, "12345678-1234-1234-1234-123456789012"],
        ["uuid", "1234567812341234123412345678901z", false, "Input should be a valid UUID, invalid character: found `z` at 31"],
        ["uuid", "me", false, "Input should be a valid UUID, invalid character: found `m` at 0"],
        ["uuid", "none", false, "Input should be a valid UUID, invalid character: found `n` at 0"],
        ["uuid", "-", false, "Input should be a valid UUID, invalid group count: expected 5, found 2"],
        ["uuid", "----", false, "Input should be a valid UUID, invalid group length in group 0: expected 8, found 0"],
        ["uuid", "{}", false, "Input should be a valid UUID, invalid group count: expected 5, found 1"],
        ["uuid", "12345678-1234-1234-1234-12345678901z", false, "Input should be a valid UUID, invalid character: found `z` at 35"],
        ["uuid", "ABCDEF12-1234-1234-1234-123456789012", true, "abcdef12-1234-1234-1234-123456789012"],
        ["uuid", "x-2-3-4-5", false, "Input should be a valid UUID, invalid character: found `x` at 0"],
        ["uuid", "1-2-3-4-x", false, "Input should be a valid UUID, invalid character: found `x` at 8"],
        ["date", "", false, "Input should be a valid date or datetime, input is too short"],
        ["date", "x", false, "Input should be a valid date or datetime, input is too short"],
        ["date", "2026", false, "Datetimes provided to dates should have zero time - e.g. be exact dates"],
        ["date", "2026-1-1", false, "Input should be a valid date or datetime, input is too short"],
        ["date", "2026-01-01", true, "2026-01-01"],
        ["date", "2026-13-01", false, "Input should be a valid date or datetime, month value is outside expected range of 1-12"],
        ["date", "2026-02-30", false, "Input should be a valid date or datetime, day value is outside expected range"],
        ["date", "2026-00-10", false, "Input should be a valid date or datetime, month value is outside expected range of 1-12"],
        ["date", "2026-01-00", false, "Input should be a valid date or datetime, day value is outside expected range"],
        ["date", "2026/01/01", false, "Input should be a valid date or datetime, invalid date separator, expected `-`"],
        ["date", "20260101", false, "Datetimes provided to dates should have zero time - e.g. be exact dates"],
        ["date", "2026-01-01T00:00:00", true, "2026-01-01"],
        ["date", "2026-01-01T10:00:00", false, "Datetimes provided to dates should have zero time - e.g. be exact dates"],
        ["date", "2026-01-01 00:00", true, "2026-01-01"],
        ["date", "2026-01-01x", false, "Input should be a valid date or datetime, invalid datetime separator, expected `T`, `t`, `_` or space"],
        ["date", "abcd-ef-gh", false, "Input should be a valid date or datetime, invalid character in year"],
        ["date", "2026-01-0a", false, "Input should be a valid date or datetime, invalid character in day"],
        ["date", "2026-0a-01", false, "Input should be a valid date or datetime, invalid character in month"],
        ["date", "1700000000", false, "Datetimes provided to dates should have zero time - e.g. be exact dates"],
        ["date", "17", false, "Datetimes provided to dates should have zero time - e.g. be exact dates"],
        ["date", "0", true, "1970-01-01"],
        ["date", "-1", false, "Datetimes provided to dates should have zero time - e.g. be exact dates"],
        ["date", "1.5", false, "Datetimes provided to dates should have zero time - e.g. be exact dates"],
        ["date", "2026-01-01Z", false, "Input should be a valid date or datetime, invalid datetime separator, expected `T`, `t`, `_` or space"],
        ["date", "2026-01-01T00:00:00Z", true, "2026-01-01"],
        ["date", "2026-01-01T00:00:00+05:45", true, "2026-01-01"],
        ["date", " 2026-01-01", false, "Input should be a valid date or datetime, invalid character in year"],
        ["date", "2026-01-01 ", false, "Input should be a valid date or datetime, input is too short"],
        ["date", "today", false, "Input should be a valid date or datetime, input is too short"],
        ["date", "0000-01-01", false, "Input should be a valid date in the format YYYY-MM-DD, year 0 is out of range"],
        ["date", "9999-12-31", true, "9999-12-31"],
        ["date", "2025-02-29", false, "Input should be a valid date or datetime, day value is outside expected range"],
        ["date", "2024-02-29", true, "2024-02-29"],
        ["date", "2026-01-32", false, "Input should be a valid date or datetime, day value is outside expected range"],
        ["date", "2026-04-31", false, "Input should be a valid date or datetime, day value is outside expected range"],
        ["date", "2026-1-01", false, "Input should be a valid date or datetime, input is too short"],
        ["date", "2026-01-1", false, "Input should be a valid date or datetime, input is too short"],
        ["date", "2026-01-", false, "Input should be a valid date or datetime, input is too short"],
        ["date", "2026-01", false, "Input should be a valid date or datetime, input is too short"],
        ["date", "2026-", false, "Input should be a valid date or datetime, input is too short"],
        ["date", "202", false, "Datetimes provided to dates should have zero time - e.g. be exact dates"],
        ["date", "12/11/2026", false, "Input should be a valid date or datetime, invalid character in year"],
        ["date", "2026-01-01T", false, "Input should be a valid date or datetime, input is too short"],
        ["date", "2026-01-01T00", false, "Input should be a valid date or datetime, input is too short"],
        ["date", "2026-01-01T00:00", true, "2026-01-01"],
        ["date", "2026-01-01T24:00:00", false, "Input should be a valid date or datetime, hour value is outside expected range of 0-23"],
        ["date", "1e3", false, "Input should be a valid date or datetime, input is too short"],
        ["date", "+5", false, "Datetimes provided to dates should have zero time - e.g. be exact dates"],
        ["date", "99999999999999999999", false, "Input should be a valid date or datetime, invalid date separator, expected `-`"],
        ["time", "", false, "Input should be in a valid time format, input is too short"],
        ["time", "x", false, "Input should be in a valid time format, input is too short"],
        ["time", "9", false, "Input should be in a valid time format, input is too short"],
        ["time", "09", false, "Input should be in a valid time format, input is too short"],
        ["time", "09:15", true, "09:15:00.000000"],
        ["time", "9:15", false, "Input should be in a valid time format, input is too short"],
        ["time", "09:15:00", true, "09:15:00.000000"],
        ["time", "09:15:30.5", true, "09:15:30.500000"],
        ["time", "24:00", false, "Input should be in a valid time format, hour value is outside expected range of 0-23"],
        ["time", "23:60", false, "Input should be in a valid time format, minute value is outside expected range of 0-59"],
        ["time", "09:60", false, "Input should be in a valid time format, minute value is outside expected range of 0-59"],
        ["time", "25:00", false, "Input should be in a valid time format, hour value is outside expected range of 0-23"],
        ["time", "09-15", false, "Input should be in a valid time format, invalid time separator, expected `:`"],
        ["time", "0915", false, "Input should be in a valid time format, input is too short"],
        ["time", "09:15Z", true, "09:15:00.000000"],
        ["time", "09:15+05:45", true, "09:15:00.000000"],
        ["time", "09:15:61", false, "Input should be in a valid time format, second value is outside expected range of 0-59"],
        ["time", "09:1", false, "Input should be in a valid time format, input is too short"],
        ["time", "09:", false, "Input should be in a valid time format, input is too short"],
        ["time", "ab:cd", false, "Input should be in a valid time format, invalid character in hour"],
        ["time", "09:15 ", false, "Input should be in a valid time format, invalid timezone sign"],
        ["time", " 09:15", false, "Input should be in a valid time format, invalid character in hour"],
        ["time", "09:15am", false, "Input should be in a valid time format, invalid timezone sign"],
        ["time", "09:15:00.1234567", true, "09:15:00.123456"],
        ["time", "3600", false, "Input should be in a valid time format, input is too short"],
        ["time", "86400", false, "Input should be in a valid time format, invalid time separator, expected `:`"],
        ["time", "86399", false, "Input should be in a valid time format, invalid time separator, expected `:`"],
        ["time", "-1", false, "Input should be in a valid time format, input is too short"],
        ["time", "1.5", false, "Input should be in a valid time format, input is too short"],
        ["time", "09:15:0", false, "Input should be in a valid time format, invalid character in second"],
        ["time", "09:15:", false, "Input should be in a valid time format, invalid character in second"],
        ["time", "09:15:00x", false, "Input should be in a valid time format, invalid timezone sign"],
        ["time", "9:5", false, "Input should be in a valid time format, input is too short"],
        ["time", "noon", false, "Input should be in a valid time format, input is too short"],
        ["time", "12:00:00.", false, "Input should be in a valid time format, second fraction digits missing after `.`"],
        ["time", "12:00:00,5", true, "12:00:00.500000"],
        ["time", "00:00", true, "00:00:00.000000"],
        ["time", "23:59:59", true, "23:59:59.000000"],
        ["time", "23:59:60", false, "Input should be in a valid time format, second value is outside expected range of 0-59"],
        ["time", "09:15+", false, "Input should be in a valid time format, invalid timezone hour"],
        ["time", "09:15+05", false, "Input should be in a valid time format, invalid timezone minute"],
        ["time", "09:15+0545", true, "09:15:00.000000"],
        ["time", "09:15-25:00", false, "Input should be in a valid time format, timezone offset must be less than 24 hours"],
        ["time", "09:15z", true, "09:15:00.000000"],
        ["time", "T09:15", false, "Input should be in a valid time format, invalid character in hour"],
        ["bool", "", false, "Input should be a valid boolean, unable to interpret input"],
        ["bool", "x", false, "Input should be a valid boolean, unable to interpret input"],
        ["bool", "true", true, "true"],
        ["bool", "TRUE", true, "true"],
        ["bool", "True", true, "true"],
        ["bool", "tRuE", true, "true"],
        ["bool", "1", true, "true"],
        ["bool", "0", true, "false"],
        ["bool", "yes", true, "true"],
        ["bool", "no", true, "false"],
        ["bool", "y", true, "true"],
        ["bool", "n", true, "false"],
        ["bool", "on", true, "true"],
        ["bool", "off", true, "false"],
        ["bool", "t", true, "true"],
        ["bool", "f", true, "false"],
        ["bool", "2", false, "Input should be a valid boolean, unable to interpret input"],
        ["bool", " true", false, "Input should be a valid boolean, unable to interpret input"],
        ["bool", "true ", false, "Input should be a valid boolean, unable to interpret input"],
        ["bool", "-1", false, "Input should be a valid boolean, unable to interpret input"],
        ["bool", "01", false, "Input should be a valid boolean, unable to interpret input"],
        ["bool", "enabled", false, "Input should be a valid boolean, unable to interpret input"],
        ["bool", "ON", true, "true"],
        ["bool", "Yes", true, "true"],
        ["bool", "NO", true, "false"],
        ["bool", "T", true, "true"],
        ["bool", "F", true, "false"],
        ["bool", "Y", true, "true"],
        ["bool", "N", true, "false"],
        ["bool", "1.0", false, "Input should be a valid boolean, unable to interpret input"],
        ["bool", "0.0", false, "Input should be a valid boolean, unable to interpret input"],
        ["bool", "null", false, "Input should be a valid boolean, unable to interpret input"],
        ["bool", "none", false, "Input should be a valid boolean, unable to interpret input"],
        ["int", "", false, "Input should be a valid integer, unable to parse string as an integer"],
        ["int", "x", false, "Input should be a valid integer, unable to parse string as an integer"],
        ["int", "1", true, "1"],
        ["int", "-1", true, "-1"],
        ["int", "+1", true, "1"],
        ["int", "1.0", true, "1"],
        ["int", "1.5", false, "Input should be a valid integer, unable to parse string as an integer"],
        ["int", " 1", true, "1"],
        ["int", "1 ", true, "1"],
        ["int", "1_000", true, "1000"],
        ["int", "1e3", false, "Input should be a valid integer, unable to parse string as an integer"],
        ["int", "0x10", false, "Input should be a valid integer, unable to parse string as an integer"],
        ["int", "99999999999999999999", true, "2147483647"],
        ["int", "\u0663", false, "Input should be a valid integer, unable to parse string as an integer"],
        ["int", "1,000", false, "Input should be a valid integer, unable to parse string as an integer"],
        ["int", "--1", false, "Input should be a valid integer, unable to parse string as an integer"],
        ["int", "1.", false, "Input should be a valid integer, unable to parse string as an integer"],
        ["int", ".0", false, "Input should be a valid integer, unable to parse string as an integer"],
        ["int", "01", true, "1"],
        ["int", "-0", true, "0"],
        ["datetime", "", false, "Input should be a valid datetime or date, input is too short"],
        ["datetime", "x", false, "Input should be a valid datetime or date, input is too short"],
        ["datetime", "2026-01-01", true, "2026-01-01T00:00:00.000000"],
        ["datetime", "2026-01-01T10:00", true, "2026-01-01T10:00:00.000000"],
        ["datetime", "2026-01-01T10:00:00Z", true, "2026-01-01T10:00:00.000000"],
        ["datetime", "2026-01-01 10:00", true, "2026-01-01T10:00:00.000000"],
        ["datetime", "2026-01-01T25:00", false, "Input should be a valid datetime or date, unexpected extra characters at the end of the input"],
        ["datetime", "1700000000", true, "2023-11-14T22:13:20.000000"],
        ["datetime", "2026-13-01T10:00", false, "Input should be a valid datetime or date, month value is outside expected range of 1-12"],
        ["datetime", "2026-01-01T10:00:00+05:45", true, "2026-01-01T04:15:00.000000"],
        ["datetime", "2026-01-01T10", false, "Input should be a valid datetime or date, unexpected extra characters at the end of the input"],
        ["datetime", "2026-01-01T10:00:00.123456789", true, "2026-01-01T10:00:00.123456"],
    ];

    [Theory]
    [MemberData(nameof(Cases))]
    public void TextIsReadAsThePythonApiReadIt(string kind, string text, bool good, string expected)
    {
        string? problem;
        string value;
        switch (kind)
        {
            case "uuid":
                problem = Inputs.Uuid(text, out var id);
                value = id.ToString();
                break;
            case "date":
                problem = Inputs.Date(text, out var day);
                value = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                break;
            case "time":
                problem = Inputs.Time(text, out var time);
                value = time.ToString("HH:mm:ss.ffffff", CultureInfo.InvariantCulture);
                break;
            case "bool":
                problem = Inputs.Bool(text, out var flag);
                value = flag ? "true" : "false";
                break;
            case "int":
                problem = Inputs.Int(text, out var number);
                value = number.ToString(CultureInfo.InvariantCulture);
                break;
            default:
                problem = Inputs.DateTime(text, out var moment);
                value = moment.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff", CultureInfo.InvariantCulture);
                break;
        }
        if (good)
        {
            Assert.Null(problem);
            Assert.Equal(expected, value);
        }
        else
        {
            Assert.Equal(expected, problem);
        }
    }

    [Fact]
    public void SeveralBadQueryParametersAreReportedTogether()
    {
        DateOnly day = default;
        Guid id = default;
        var error = Assert.Throws<Core.AppError>(() => Query.All(
            () => throw Query.Invalid("start_date", Inputs.Date("x", out day)!),
            () => Inputs.Date("2026-01-01", out day),
            () => throw Query.Invalid("person", Inputs.Uuid("zzz", out id)!)));
        var fields = (List<object?>)((Dictionary<string, object?>)error.Details)["fields"]!;
        Assert.Equal(["start_date", "person"], fields.Select(f => (string)((Dictionary<string, object?>)f!)["field"]!));
    }
}
