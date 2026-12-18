using System.Globalization;
using Bogus;

namespace Anwebte.Core.Variables;

/// <summary>Postman's <c>{{$...}}</c> dynamic variables. Each use generates a fresh value.</summary>
public static class DynamicVariables
{
    static readonly ThreadLocal<Faker> Fake = new(() => new Faker("en"));
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    static readonly Dictionary<string, Func<Faker, string>> Map = new(StringComparer.Ordinal)
    {
        ["$guid"] = _ => Guid.NewGuid().ToString(),
        ["$randomUUID"] = _ => Guid.NewGuid().ToString(),
        ["$timestamp"] = _ => DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(Inv),
        ["$isoTimestamp"] = _ => DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", Inv),
        ["$randomAlphaNumeric"] = f => f.Random.AlphaNumeric(1),
        ["$randomBoolean"] = f => f.Random.Bool() ? "true" : "false",
        ["$randomInt"] = f => f.Random.Int(0, 1000).ToString(Inv),
        ["$randomColor"] = f => f.Commerce.Color(),
        ["$randomHexColor"] = f => f.Internet.Color(),
        ["$randomAbbreviation"] = f => f.Hacker.Abbreviation(),
        ["$randomIP"] = f => f.Internet.Ip(),
        ["$randomIPV6"] = f => f.Internet.Ipv6(),
        ["$randomMACAddress"] = f => f.Internet.Mac(),
        ["$randomPassword"] = f => f.Internet.Password(15),
        ["$randomLocale"] = f => f.Random.ArrayElement(["en", "de", "fr", "es", "it", "tr", "ja", "pt", "nl", "sv"]),
        ["$randomUserAgent"] = f => f.Internet.UserAgent(),
        ["$randomProtocol"] = f => f.Random.ArrayElement(["http", "https"]),
        ["$randomSemver"] = f => f.System.Semver(),
        ["$randomFirstName"] = f => f.Name.FirstName(),
        ["$randomLastName"] = f => f.Name.LastName(),
        ["$randomFullName"] = f => f.Name.FullName(),
        ["$randomNamePrefix"] = f => f.Name.Prefix(),
        ["$randomNameSuffix"] = f => f.Name.Suffix(),
        ["$randomJobArea"] = f => f.Name.JobArea(),
        ["$randomJobDescriptor"] = f => f.Name.JobDescriptor(),
        ["$randomJobTitle"] = f => f.Name.JobTitle(),
        ["$randomJobType"] = f => f.Name.JobType(),
        ["$randomPhoneNumber"] = f => f.Phone.PhoneNumber("###-###-####"),
        ["$randomPhoneNumberExt"] = f => f.Phone.PhoneNumber("##-###-###-####"),
        ["$randomCity"] = f => f.Address.City(),
        ["$randomStreetName"] = f => f.Address.StreetName(),
        ["$randomStreetAddress"] = f => f.Address.StreetAddress(),
        ["$randomCountry"] = f => f.Address.Country(),
        ["$randomCountryCode"] = f => f.Address.CountryCode(),
        ["$randomLatitude"] = f => f.Address.Latitude().ToString("0.0000", Inv),
        ["$randomLongitude"] = f => f.Address.Longitude().ToString("0.0000", Inv),
        ["$randomAvatarImage"] = f => f.Internet.Avatar(),
        ["$randomImageUrl"] = f => f.Image.PicsumUrl(),
        ["$randomAbstractImage"] = f => f.Image.PicsumUrl(),
        ["$randomDomainName"] = f => f.Internet.DomainName(),
        ["$randomDomainSuffix"] = f => f.Internet.DomainSuffix(),
        ["$randomDomainWord"] = f => f.Internet.DomainWord(),
        ["$randomEmail"] = f => f.Internet.Email(),
        ["$randomExampleEmail"] = f => f.Internet.ExampleEmail(),
        ["$randomUserName"] = f => f.Internet.UserName(),
        ["$randomUrl"] = f => f.Internet.Url(),
        ["$randomFileName"] = f => f.System.FileName(),
        ["$randomFileType"] = f => f.System.FileType(),
        ["$randomFileExt"] = f => f.System.FileExt(),
        ["$randomCommonFileName"] = f => f.System.CommonFileName(),
        ["$randomCommonFileType"] = f => f.System.CommonFileType(),
        ["$randomCommonFileExt"] = f => f.System.CommonFileExt(),
        ["$randomFilePath"] = f => f.System.FilePath(),
        ["$randomDirectoryPath"] = f => f.System.DirectoryPath(),
        ["$randomMimeType"] = f => f.System.MimeType(),
        ["$randomPrice"] = f => f.Commerce.Price(),
        ["$randomCurrencyCode"] = f => f.Finance.Currency().Code,
        ["$randomCurrencyName"] = f => f.Finance.Currency().Description,
        ["$randomCurrencySymbol"] = f => f.Finance.Currency(includeFundCodes: false) is { Symbol.Length: > 0 } c ? c.Symbol : "$",
        ["$randomBitcoin"] = f => f.Finance.BitcoinAddress(),
        ["$randomBankAccount"] = f => f.Finance.Account(),
        ["$randomBankAccountName"] = f => f.Finance.AccountName(),
        ["$randomCreditCardMask"] = f => f.Finance.CreditCardNumber()[^4..],
        ["$randomBankAccountBic"] = f => f.Finance.Bic(),
        ["$randomBankAccountIban"] = f => f.Finance.Iban(),
        ["$randomTransactionType"] = f => f.Finance.TransactionType(),
        ["$randomCompanyName"] = f => f.Company.CompanyName(),
        ["$randomCompanySuffix"] = f => f.Company.CompanySuffix(),
        ["$randomCatchPhrase"] = f => f.Company.CatchPhrase(),
        ["$randomBs"] = f => f.Company.Bs(),
        ["$randomProductName"] = f => f.Commerce.ProductName(),
        ["$randomProduct"] = f => f.Commerce.Product(),
        ["$randomProductMaterial"] = f => f.Commerce.ProductMaterial(),
        ["$randomProductAdjective"] = f => f.Commerce.ProductAdjective(),
        ["$randomDepartment"] = f => f.Commerce.Department(1),
        ["$randomDateFuture"] = f => f.Date.Future().ToString("R", Inv),
        ["$randomDatePast"] = f => f.Date.Past().ToString("R", Inv),
        ["$randomDateRecent"] = f => f.Date.Recent().ToString("R", Inv),
        ["$randomWeekday"] = f => f.Date.Weekday(),
        ["$randomMonth"] = f => f.Date.Month(),
        ["$randomWord"] = f => f.Lorem.Word(),
        ["$randomWords"] = f => f.Lorem.Sentence(3).TrimEnd('.'),
        ["$randomLoremWord"] = f => f.Lorem.Word(),
        ["$randomLoremWords"] = f => string.Join(' ', f.Lorem.Words(3)),
        ["$randomLoremSentence"] = f => f.Lorem.Sentence(),
        ["$randomLoremSentences"] = f => f.Lorem.Sentences(3, " "),
        ["$randomLoremParagraph"] = f => f.Lorem.Paragraph(),
        ["$randomLoremParagraphs"] = f => f.Lorem.Paragraphs(3),
        ["$randomLoremText"] = f => f.Lorem.Text(),
        ["$randomLoremSlug"] = f => f.Lorem.Slug(),
        ["$randomLoremLines"] = f => f.Lorem.Lines(3),
        ["$randomNoun"] = f => f.Hacker.Noun(),
        ["$randomVerb"] = f => f.Hacker.Verb(),
        ["$randomIngverb"] = f => f.Hacker.IngVerb(),
        ["$randomAdjective"] = f => f.Hacker.Adjective(),
        ["$randomPhrase"] = f => f.Hacker.Phrase(),
        ["$randomDatabaseColumn"] = f => f.Database.Column(),
        ["$randomDatabaseType"] = f => f.Database.Type(),
        ["$randomDatabaseCollation"] = f => f.Database.Collation(),
        ["$randomDatabaseEngine"] = f => f.Database.Engine(),
    };

    public static IReadOnlyCollection<string> Names => Map.Keys;

    public static bool TryGet(string name, out string value)
    {
        if (Map.TryGetValue(name, out var gen))
        {
            // A few faker lists contain empty entries; retry so a variable never resolves to "".
            value = "";
            for (var i = 0; i < 8 && value.Length == 0; i++) value = gen(Fake.Value!);
            return true;
        }
        value = "";
        return false;
    }
}
