namespace TaskMgrLite.Core;

public static partial class SelfTest
{
    private static void ProcessParserMatchesReferenceOracle()
    {
        string summary = ProcessReferenceOracle.VerifyLive();
        Log.WriteLine("[test] oracle " + summary);
    }

    private static void OracleComparisonRejectsFieldMismatch()
    {
        var reference = new Dictionary<uint, OracleReferenceEntry>
        {
            [100] = new(10, "a.exe", 1000, true),
            [200] = new(10, "b.exe", 2000, true),
            [300] = new(10, "c.exe", 3000, true)
        };
        var parser = new Dictionary<uint, OracleParsedEntry>
        {
            [100] = new(10, "A.EXE", 1000),
            [200] = new(10, "b.exe", 2000),
            [300] = new(10, "c.exe", 3000)
        };

        True(ProcessReferenceOracle.Compare(reference, parser).Passed, "identical fields and case-insensitive name pass");

        parser[200] = parser[200] with { CreateTime = 2001 };
        True(!ProcessReferenceOracle.Compare(reference, parser).Passed, "create time mismatch fails");

        parser[200] = parser[200] with { CreateTime = 2000, ParentPid = 11 };
        True(!ProcessReferenceOracle.Compare(reference, parser).Passed, "ppid mismatch fails");

        parser[200] = new OracleParsedEntry(10, "other.exe", 2000);
        True(!ProcessReferenceOracle.Compare(reference, parser).Passed, "name mismatch fails");

        parser[200] = new OracleParsedEntry(10, "b.exe", 2000);
        parser[301] = new OracleParsedEntry(1, "x1.exe", 1);
        parser[302] = new OracleParsedEntry(1, "x2.exe", 2);
        True(ProcessReferenceOracle.Compare(reference, parser).Passed, "two transient extra rows tolerated");

        parser[303] = new OracleParsedEntry(1, "x3.exe", 3);
        True(!ProcessReferenceOracle.Compare(reference, parser).Passed, "three extra rows fail");
    }
}
