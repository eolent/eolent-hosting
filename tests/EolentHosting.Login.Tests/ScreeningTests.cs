using System;
using System.IO;
using System.Linq;
using System.Text;
using EolentHosting.Login.SignUp.Screening;

namespace EolentHosting.Login.Tests;

/// <summary>S4: the matching rule as a unit of its own, the readers of the three lists, and the index.</summary>
public sealed class ScreeningTests
{
    private static MemoryStream Text(string text) => new MemoryStream(Encoding.UTF8.GetBytes(text));

    [Theory]
    [InlineData("Žluťoučký Kůň", "kun zlutoucky")]
    [InlineData("MÜLLER-Lüdenscheidt", "ludenscheidt muller")]
    [InlineData("O'Brien, Patrick", "obrien patrick")]
    [InlineData("Путин Владимир", "putin vladimir")]
    [InlineData("  Xi   JINPING ", "jinping xi")]
    [InlineData("Søren Ørsted", "orsted soren")]
    public void A_name_is_lower_case_without_accents_or_punctuation_with_its_words_sorted(string name, string expected)
        => Assert.Equal(expected, string.Join(' ', NameMatcher.Words(name)));

    [Theory]
    [InlineData("Acme s.r.o.", "acme")]
    [InlineData("ACME, spol. s r.o.", "acme")]
    [InlineData("Acme Ltd", "acme")]
    [InlineData("Acme L.L.C.", "acme")]
    [InlineData("Acme Inc.", "acme")]
    [InlineData("Acme GmbH", "acme")]
    [InlineData("OOO Acme", "acme")]
    [InlineData("Ltd", "ltd")]
    public void Legal_forms_are_dropped_unless_nothing_else_is_left(string name, string expected)
        => Assert.Equal(expected, string.Join(' ', NameMatcher.Words(name)));

    private static double Score(string a, string b) => NameMatcher.Score(NameMatcher.Words(a), NameMatcher.Words(b));

    [Fact]
    public void The_same_words_in_another_order_or_form_are_an_exact_match_with_score_one()
    {
        Assert.Equal(1.0, Score("Vladimir Putin", "PUTIN, Vladimir"));
        Assert.Equal(1.0, Score("Gazprombank", "Gazprombank JSC"));
        Assert.Equal(1.0, Score("Gazprombank s.r.o.", "GAZPROMBANK (Ltd)"));
        Assert.Equal(1.0, Score("Владимир Путин", "Vladimir Putin"));
        Assert.True(NameMatcher.Exact(NameMatcher.Words("Xi Jinping"), NameMatcher.Words("Jinping XI")));
    }

    [Fact]
    public void A_russian_name_with_or_without_the_patronymic_is_a_possible_match_either_way()
    {
        var withPatronymic = Score("Vladimir Vladimirovich Putin", "Vladimir Putin");
        var without = Score("Vladimir Putin", "Vladimir Vladimirovich PUTIN");

        Assert.InRange(withPatronymic, NameMatcher.Threshold, 0.99);
        Assert.Equal(withPatronymic, without);
        Assert.InRange(Score("Wladimir Putin", "Vladimir Putin"), NameMatcher.Threshold, 0.99);
        Assert.InRange(Score("Sergei Viktorovich Lavrov", "Lavrov Sergey"), 0.8, 0.99);
    }

    [Fact]
    public void A_chinese_name_is_found_family_name_first_or_last_and_with_another_word_break()
    {
        Assert.Equal(1.0, Score("Xi Jinping", "Jinping Xi"));
        Assert.InRange(Score("Xi Jin Ping", "Xi Jinping"), NameMatcher.Threshold, 0.99);
        Assert.InRange(Score("Jin Ping Xi", "Xi Jinping"), NameMatcher.Threshold, 0.99);
    }

    [Fact]
    public void Names_that_are_merely_alike_are_not_a_match_and_one_word_never_matches_by_containment()
    {
        Assert.True(Score("Eva Novakova", "Eva Novak") < NameMatcher.Threshold);
        Assert.True(Score("Putin", "Vladimir Putin") < NameMatcher.Threshold);
        Assert.True(Score("John Smith", "Jane Smythe") < NameMatcher.Threshold);
        Assert.Equal(0, NameMatcher.Score([], ["x"]));
        Assert.False(NameMatcher.IsPossibleMatch(0.8999));
    }

    [Fact]
    public void The_threshold_is_inclusive_and_a_score_of_one_means_identical_words_and_nothing_else()
    {
        Assert.True(NameMatcher.IsPossibleMatch(Score("abcdefghij", "abcdefghik")));
        Assert.Equal(0.9, Score("abcdefghij", "abcdefghik"), 6);
        Assert.True(Score("Jin Ping", "Jinping") < 1.0);
    }

    internal const string UkXml = """
        <?xml version="1.0" encoding="utf-8"?>
        <Designations>
          <Designation>
            <UniqueID>RUS0001</UniqueID>
            <Names>
              <Name><Name1>Vladimir</Name1><Name2>Vladimirovich</Name2><Name6>PUTIN</Name6><NameType>Primary Name</NameType></Name>
              <Name><Name6>Poutine</Name6><NameType>Alias</NameType></Name>
            </Names>
            <NonLatinNames><NonLatinName><NameNonLatinScript>Путин Владимир Владимирович</NameNonLatinScript></NonLatinName></NonLatinNames>
            <IndividualEntityShip>Individual</IndividualEntityShip>
            <Addresses><Address><AddressCountry>Russia</AddressCountry></Address></Addresses>
            <IndividualDetails><Individual><DOBs><DOB>07/10/1952</DOB></DOBs><Nationalities><Nationality>Russia</Nationality></Nationalities></Individual></IndividualDetails>
          </Designation>
          <Designation>
            <UniqueID>RUS0002</UniqueID>
            <Names><Name><Name6>GAZPROMBANK JOINT STOCK COMPANY</Name6><NameType>Primary Name</NameType></Name></Names>
            <IndividualEntityShip>Entity</IndividualEntityShip>
          </Designation>
          <Designation>
            <UniqueID>SHIP0001</UniqueID>
            <Names><Name><Name6>PUTIN STAR</Name6><NameType>Primary Name</NameType></Name></Names>
            <IndividualEntityShip>Ship</IndividualEntityShip>
          </Designation>
        </Designations>
        """;

    internal const string EuXml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <export xmlns="http://eu.europa.ec/fpi/fsd/export" generationDate="2026-12-18T10:00:00.000+01:00">
          <sanctionEntity logicalId="13" euReferenceNumber="EU.1.1">
            <subjectType code="person" classificationCode="P"/>
            <nameAlias wholeName="Aleksandr Grigoryevich LUKASHENKO" firstName="Aleksandr" lastName="Lukashenko" logicalId="14"/>
            <nameAlias wholeName="Alexander Lukashenko" logicalId="15"/>
            <citizenship countryIso2Code="BY" countryDescription="BELARUS"/>
            <birthdate birthdate="1954-08-30" year="1954" countryIso2Code="RU"/>
          </sanctionEntity>
          <sanctionEntity logicalId="99">
            <subjectType code="enterprise" classificationCode="E"/>
            <nameAlias wholeName="Belaruskali OAO"/>
            <address countryIso2Code="BY" countryDescription="BELARUS"/>
          </sanctionEntity>
        </export>
        """;

    internal const string SdnCsv = """
        100,"PUTIN, Vladimir Vladimirovich","individual","RUSSIA-EO14024",-0- ,-0- ,-0- ,-0- ,-0- ,-0- ,-0- ,"DOB 07 Oct 1952; POB Leningrad, Russia; nationality Russia; Gender Male."
        200,"GAZPROMBANK, JSC",-0- ,"RUSSIA-EO14024",-0- ,-0- ,-0- ,-0- ,-0- ,-0- ,-0- ,"a.k.a. 'GPB'."
        300,"STAR OF THE SEA","vessel","SDGT",-0- ,-0- ,-0- ,-0- ,-0- ,-0- ,-0- ,-0-
        """;

    internal const string AltCsv = """
        100,1,"aka","PUTIN, Vladimir",-0-
        200,2,"aka","GPB",-0-
        """;

    internal const string AddCsv = """
        200,5,"Nametkina Street 16","Moscow","Russia",-0-
        """;

    [Fact]
    public void The_uk_list_gives_individuals_and_entities_with_every_name_and_leaves_ships_out()
    {
        var entries = ListParsers.ReadUk(Text(UkXml));

        Assert.Equal(["RUS0001", "RUS0002"], entries.Select(static e => e.Id));
        var putin = entries[0];
        Assert.Equal((SanctionsList.Uk, PartyKind.Person), (putin.List, putin.Kind));
        Assert.Equal("Vladimir Vladimirovich PUTIN", putin.PrimaryName);
        Assert.Contains("Poutine", putin.Names);
        Assert.Contains("Путин Владимир Владимирович", putin.Names);
        Assert.Contains("Russia", putin.Countries);
        Assert.Equal(["07/10/1952"], putin.BirthDates);
        Assert.Equal(PartyKind.Organisation, entries[1].Kind);
    }

    [Fact]
    public void The_eu_list_gives_persons_and_enterprises_whatever_the_namespace()
    {
        var entries = ListParsers.ReadEu(Text(EuXml));

        Assert.Equal(["13", "99"], entries.Select(static e => e.Id));
        Assert.Equal(["Aleksandr Grigoryevich LUKASHENKO", "Alexander Lukashenko"], entries[0].Names);
        Assert.Equal(["BELARUS"], entries[0].Countries);
        Assert.Equal(["1954-08-30"], entries[0].BirthDates);
        Assert.Equal((PartyKind.Organisation, "Belaruskali OAO"), (entries[1].Kind, entries[1].PrimaryName));
        Assert.Equal(["BELARUS"], entries[1].Countries);
    }

    [Fact]
    public void The_ofac_list_joins_the_aliases_and_the_countries_and_reads_birth_dates_from_the_remarks()
    {
        var entries = ListParsers.ReadOfac(Text(SdnCsv), Text(AltCsv), Text(AddCsv));

        Assert.Equal(["100", "200"], entries.Select(static e => e.Id));
        Assert.Equal(PartyKind.Person, entries[0].Kind);
        Assert.Equal(["PUTIN, Vladimir Vladimirovich", "PUTIN, Vladimir"], entries[0].Names);
        Assert.Equal(["07 Oct 1952"], entries[0].BirthDates);
        Assert.Equal(["Russia"], entries[0].Countries);
        Assert.Equal(PartyKind.Organisation, entries[1].Kind);
        Assert.Equal(["GAZPROMBANK, JSC", "GPB"], entries[1].Names);
        Assert.Equal(["Russia"], entries[1].Countries);
    }

    private static ScreeningIndex Index() => new([.. ListParsers.ReadUk(Text(UkXml)), .. ListParsers.ReadEu(Text(EuXml)), .. ListParsers.ReadOfac(Text(SdnCsv), Text(AltCsv), Text(AddCsv))]);

    [Fact]
    public void A_name_from_each_list_is_found_in_every_naming_form_and_persons_meet_only_persons()
    {
        var index = Index();

        var putin = index.Search("Vladimir Putin", PartyKind.Person);
        Assert.Equal(["Ofac:100", "Uk:RUS0001"], putin.Select(static h => h.Key).Order());
        Assert.All(putin, static h => Assert.True(h.Score >= NameMatcher.Threshold));
        Assert.Equal("Aleksandr Grigoryevich LUKASHENKO", Assert.Single(index.Search("Aleksandr Lukashenko", PartyKind.Person)).MatchedName);
        Assert.Equal("Alexander Lukashenko", Assert.Single(index.Search("Lukashenko Alexander", PartyKind.Person)).MatchedName);
        Assert.Contains(index.Search("Путин Владимир", PartyKind.Person), static h => h.Entry.List == SanctionsList.Uk);

        // An organisation named like a person is not a hit for a person, and the other way round.
        Assert.Empty(index.Search("Gazprombank", PartyKind.Person));
        Assert.Equal(["Ofac:200", "Uk:RUS0002"], index.Search("Gazprombank", PartyKind.Organisation).Select(static h => h.Key).Order());
        Assert.Equal(["Eu:99"], index.Search("Belaruskali Ltd", PartyKind.Organisation).Select(static h => h.Key));
        Assert.Empty(index.Search("Vladimir Putin", PartyKind.Organisation));
    }

    [Fact]
    public void Exact_hits_come_before_possible_ones_and_nothing_found_is_an_empty_list()
    {
        var hits = Index().Search("Vladimir Vladimirovich Putin", PartyKind.Person);

        Assert.True(hits[0].Exact);
        Assert.Equal(1.0, hits[0].Score);
        Assert.Empty(Index().Search("Eva Novakova", PartyKind.Person));
        Assert.Empty(Index().Search("  ", PartyKind.Person));
        Assert.Empty(Index().Search(null, PartyKind.Organisation));
    }

    [Fact]
    public void A_different_country_or_birth_date_is_shown_with_the_hit_and_never_removes_it()
    {
        var hit = Assert.Single(Index().Search("Aleksandr Lukashenko", PartyKind.Person));

        // The caller sees the listed countries and birth dates next to the hit; the hit is there whatever the person's own country is.
        Assert.Equal(["BELARUS"], hit.Entry.Countries);
        Assert.Equal(["1954-08-30"], hit.Entry.BirthDates);
    }

    [Fact]
    public void The_lists_load_from_a_directory_all_three_or_not_at_all()
    {
        var dir = Directory.CreateTempSubdirectory("lists").FullName;
        try
        {
            File.WriteAllText(Path.Combine(dir, "uk.xml"), UkXml);
            File.WriteAllText(Path.Combine(dir, "eu.xml"), EuXml);
            var small = new ListLoader.Minimums(1, 1, 1);

            // OFAC missing.
            Assert.Contains("Ofac list is not there", Assert.Throws<ListLoadException>(() => ListLoader.Load(dir, small)).Message, StringComparison.Ordinal);

            File.WriteAllText(Path.Combine(dir, "sdn.csv"), SdnCsv);
            File.WriteAllText(Path.Combine(dir, "alt.csv"), AltCsv);
            File.WriteAllText(Path.Combine(dir, "add.csv"), AddCsv);
            var loaded = ListLoader.Load(dir, small);
            Assert.Equal([2, 2, 2], loaded.Infos.OrderBy(static i => i.List).Select(static i => i.Entries));
            Assert.Equal(6, loaded.Index.Entries.Count);

            // A list that is cut off (too few entries) is refused, and so is a file that is not XML.
            Assert.Contains("only 2 entries", Assert.Throws<ListLoadException>(() => ListLoader.Load(dir, new ListLoader.Minimums(1000, 1, 1))).Message, StringComparison.Ordinal);
            File.WriteAllText(Path.Combine(dir, "eu.xml"), "<html>EU Login");
            Assert.Contains("Eu list could not be read", Assert.Throws<ListLoadException>(() => ListLoader.Load(dir, small)).Message, StringComparison.Ordinal);

            // The version follows the files.
            File.WriteAllText(Path.Combine(dir, "eu.xml"), EuXml);
            var before = ListLoader.Load(dir, small).Version;
            File.WriteAllText(Path.Combine(dir, "eu.xml"), EuXml + "\n<!-- updated -->");
            Assert.NotEqual(before, ListLoader.Load(dir, small).Version);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void The_screen_file_command_reports_blocked_countries_and_possible_matches_and_exits_2()
    {
        var dir = Directory.CreateTempSubdirectory("screen").FullName;
        try
        {
            File.WriteAllText(Path.Combine(dir, "uk.xml"), UkXml);
            File.WriteAllText(Path.Combine(dir, "eu.xml"), EuXml);
            File.WriteAllText(Path.Combine(dir, "sdn.csv"), SdnCsv);
            File.WriteAllText(Path.Combine(dir, "alt.csv"), AltCsv);
            File.WriteAllText(Path.Combine(dir, "add.csv"), AddCsv);
            var accounts = Path.Combine(dir, "accounts.csv");
            File.WriteAllText(accounts, "label,name,organisation,country\n1,Jan Novak,individual,CZ\n2,Vladimir Putin,,RU\n3,Eva Svobodova,\"Gazprombank, JSC\",CZ\n4,Anna Test,,XX\n");
            var blocked = Path.Combine(dir, "blocked.json");
            File.WriteAllText(blocked, "{\"countries\":[\"RU\"],\"regions\":[]}");
            var output = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
            var error = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
            var code = ScreenFileCommand.Run(["--screen-file", accounts, "--lists", dir, "--blocked", blocked], output, error, new ListLoader.Minimums(1, 1, 1));
            var text = output.ToString();
            Assert.Equal(2, code);
            Assert.Contains("line 2 [1] OK", text, StringComparison.Ordinal);
            Assert.Contains("BLOCKED COUNTRY RU", text, StringComparison.Ordinal);
            Assert.Contains("EXACT", text, StringComparison.Ordinal);
            Assert.Contains("organisation matches", text, StringComparison.Ordinal);
            Assert.Contains("not a country code", text, StringComparison.Ordinal);
            Assert.Contains("4 accounts checked, 3 to look at.", text, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void The_screen_file_command_needs_the_blocked_countries_and_exits_1_on_a_missing_file()
    {
        var output = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
        var error = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
        var missing = Path.Combine(Path.GetTempPath(), "no-such-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(missing);
        try
        {
            File.WriteAllText(Path.Combine(missing, "uk.xml"), UkXml);
            File.WriteAllText(Path.Combine(missing, "eu.xml"), EuXml);
            File.WriteAllText(Path.Combine(missing, "sdn.csv"), SdnCsv);
            File.WriteAllText(Path.Combine(missing, "alt.csv"), AltCsv);
            File.WriteAllText(Path.Combine(missing, "add.csv"), AddCsv);
            var accounts = Path.Combine(missing, "accounts.csv");
            File.WriteAllText(accounts, "label,name,organisation,country\n1,Jan Novak,,CZ\n");
            var small = new ListLoader.Minimums(1, 1, 1);

            Assert.Equal(1, ScreenFileCommand.Run(["--screen-file", accounts, "--lists", missing], output, error, small));
            Assert.Contains("required", error.ToString(), StringComparison.Ordinal);
            Assert.Equal(1, ScreenFileCommand.Run(["--screen-file", accounts, "--lists", missing, "--blocked", Path.Combine(missing, "nope.json")], output, error, small));
            Assert.Equal(1, ScreenFileCommand.Run(["--screen-file", Path.Combine(missing, "nope.csv"), "--lists", missing, "--blocked", accounts], output, error, small));
        }
        finally
        {
            Directory.Delete(missing, true);
        }
    }

    [Fact]
    public void A_ukrainian_account_is_checked_against_the_occupied_regions_or_sent_to_review_without_one()
    {
        var dir = Directory.CreateTempSubdirectory("screen-ua").FullName;
        try
        {
            File.WriteAllText(Path.Combine(dir, "uk.xml"), UkXml);
            File.WriteAllText(Path.Combine(dir, "eu.xml"), EuXml);
            File.WriteAllText(Path.Combine(dir, "sdn.csv"), SdnCsv);
            File.WriteAllText(Path.Combine(dir, "alt.csv"), AltCsv);
            File.WriteAllText(Path.Combine(dir, "add.csv"), AddCsv);
            var blocked = Path.Combine(dir, "blocked.json");
            File.WriteAllText(blocked, "{\"countries\":[\"RU\"],\"regions\":[\"crimea\"]}");
            var small = new ListLoader.Minimums(1, 1, 1);
            string Run(string csv)
            {
                var accounts = Path.Combine(dir, "accounts.csv");
                File.WriteAllText(accounts, csv);
                var output = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
                ScreenFileCommand.Run(["--screen-file", accounts, "--lists", dir, "--blocked", blocked], output, new StringWriter(System.Globalization.CultureInfo.InvariantCulture), small);
                return output.ToString();
            }

            var withRegion = Run("label,name,organisation,country,region\n1,Olga A,,UA,crimea\n2,Olga B,,UA,other\n");
            Assert.Contains("BLOCKED REGION crimea", withRegion, StringComparison.Ordinal);
            Assert.Contains("line 3 [2] OK", withRegion, StringComparison.Ordinal);
            Assert.Contains("no region", Run("label,name,organisation,country\n1,Olga A,,UA\n"), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
