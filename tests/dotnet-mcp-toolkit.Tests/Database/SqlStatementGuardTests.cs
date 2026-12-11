using DotnetMcpToolkit.Database;

namespace DotnetMcpToolkit.Tests.Database;

public sealed class SqlStatementGuardTests
{
    [Theory]
    [InlineData("SELECT 1", SqlStatementKind.Read)]
    [InlineData("  select * from users", SqlStatementKind.Read)]
    [InlineData("-- note\nSELECT 1", SqlStatementKind.Read)]
    [InlineData("/* note */ SELECT 1", SqlStatementKind.Read)]
    [InlineData("EXPLAIN SELECT 1", SqlStatementKind.Read)]
    [InlineData("SHOW TABLES", SqlStatementKind.Read)]
    [InlineData("DESCRIBE users", SqlStatementKind.Read)]
    [InlineData("VALUES (1)", SqlStatementKind.Read)]
    [InlineData("PRAGMA table_list", SqlStatementKind.Read)]
    [InlineData("PRAGMA = 1", SqlStatementKind.Write)]
    [InlineData("PRAGMA journal_mode = WAL", SqlStatementKind.Write)]
    [InlineData("PRAGMA foreign_keys(1)", SqlStatementKind.Read)]
    [InlineData("PRAGMA table_info(t)", SqlStatementKind.Read)]
    [InlineData("INSERT INTO t VALUES (1)", SqlStatementKind.Write)]
    [InlineData("update t set a = 1", SqlStatementKind.Write)]
    [InlineData("DELETE FROM t", SqlStatementKind.Write)]
    [InlineData("MERGE INTO t USING s ON 1 = 1", SqlStatementKind.Write)]
    [InlineData("REPLACE INTO t VALUES (1)", SqlStatementKind.Write)]
    [InlineData("TRUNCATE t", SqlStatementKind.Write)]
    [InlineData("CALL proc()", SqlStatementKind.Write)]
    [InlineData("EXEC sp_who", SqlStatementKind.Write)]
    [InlineData("CREATE TABLE t (a int)", SqlStatementKind.Ddl)]
    [InlineData("alter table t add column b int", SqlStatementKind.Ddl)]
    [InlineData("DROP TABLE t", SqlStatementKind.Ddl)]
    [InlineData("GRANT SELECT ON t TO u", SqlStatementKind.Ddl)]
    [InlineData("VACUUM", SqlStatementKind.Ddl)]
    [InlineData("", SqlStatementKind.Unknown)]
    [InlineData("-- only a comment", SqlStatementKind.Unknown)]
    [InlineData("(SELECT 1)", SqlStatementKind.Unknown)]
    [InlineData("BEGIN", SqlStatementKind.Unknown)]
    public void Classify_LeadingKeyword_ReturnsExpectedKind(string sql, SqlStatementKind expected)
    {
        var kind = SqlStatementGuard.Classify(sql);

        Assert.Equal(expected, kind);
    }

    [Theory]
    [InlineData("PRAGMA table_info", SqlStatementKind.Read)]
    [InlineData("PRAGMA table_xinfo", SqlStatementKind.Read)]
    [InlineData("PRAGMA index_list", SqlStatementKind.Read)]
    [InlineData("PRAGMA index_info", SqlStatementKind.Read)]
    [InlineData("PRAGMA index_xinfo", SqlStatementKind.Read)]
    [InlineData("PRAGMA foreign_key_list", SqlStatementKind.Read)]
    [InlineData("PRAGMA database_list", SqlStatementKind.Read)]
    [InlineData("PRAGMA compile_options", SqlStatementKind.Read)]
    [InlineData("PRAGMA user_version", SqlStatementKind.Read)]
    [InlineData("PRAGMA schema_version", SqlStatementKind.Read)]
    [InlineData("PRAGMA page_count", SqlStatementKind.Read)]
    [InlineData("PRAGMA page_size", SqlStatementKind.Read)]
    [InlineData("PRAGMA encoding", SqlStatementKind.Read)]
    [InlineData("PRAGMA journal_mode", SqlStatementKind.Read)]
    [InlineData("PRAGMA foreign_keys", SqlStatementKind.Read)]
    [InlineData("PRAGMA collation_list", SqlStatementKind.Read)]
    [InlineData("PRAGMA function_list", SqlStatementKind.Read)]
    [InlineData("PRAGMA pragma_list", SqlStatementKind.Read)]
    [InlineData("PRAGMA freelist_count", SqlStatementKind.Read)]
    [InlineData("PRAGMA main.table_info", SqlStatementKind.Read)]
    [InlineData("PRAGMA temp.table_xinfo", SqlStatementKind.Read)]
    [InlineData("PRAGMA main.index_list", SqlStatementKind.Read)]
    public void Classify_AllowedPragmas_ReturnsRead(string sql, SqlStatementKind expected)
    {
        var kind = SqlStatementGuard.Classify(sql);

        Assert.Equal(expected, kind);
    }

    [Theory]
    [InlineData("PRAGMA main.table_info(x)", SqlStatementKind.Read)]
    [InlineData("PRAGMA temp.table_xinfo(y)", SqlStatementKind.Read)]
    [InlineData("PRAGMA main.index_list(z)", SqlStatementKind.Read)]
    public void Classify_AllowedPragmaWithParenthesizedArg_ReturnsRead(string sql, SqlStatementKind expected)
    {
        var kind = SqlStatementGuard.Classify(sql);

        Assert.Equal(expected, kind);
    }

    [Theory]
    [InlineData("PRAGMA optimize", SqlStatementKind.Write)]
    [InlineData("PRAGMA wal_checkpoint", SqlStatementKind.Write)]
    [InlineData("PRAGMA incremental_vacuum", SqlStatementKind.Write)]
    [InlineData("PRAGMA shrink_memory", SqlStatementKind.Write)]
    [InlineData("PRAGMA integrity_check", SqlStatementKind.Write)]
    [InlineData("PRAGMA main.optimize", SqlStatementKind.Write)]
    [InlineData("PRAGMA temp.wal_checkpoint", SqlStatementKind.Write)]
    public void Classify_DisallowedPragmas_ReturnsWrite(string sql, SqlStatementKind expected)
    {
        var kind = SqlStatementGuard.Classify(sql);

        Assert.Equal(expected, kind);
    }

    [Theory]
    [InlineData("WITH c AS (SELECT 1) SELECT * FROM c", SqlStatementKind.Read)]
    [InlineData("WITH RECURSIVE c(n) AS (SELECT 1 UNION ALL SELECT n + 1 FROM c WHERE n < 3) SELECT n FROM c", SqlStatementKind.Read)]
    [InlineData("WITH a AS (SELECT 1), b AS MATERIALIZED (SELECT 2) SELECT * FROM a, b", SqlStatementKind.Read)]
    [InlineData("WITH a AS (SELECT 1) DELETE FROM t", SqlStatementKind.Write)]
    [InlineData("WITH a AS (SELECT 1) DROP TABLE t", SqlStatementKind.Ddl)]
    [InlineData("WITH a AS (SELECT 1) BOGUS", SqlStatementKind.Unknown)]
    [InlineData("WITH a AS (SELECT 1", SqlStatementKind.Unknown)]
    public void Classify_WithStatement_UsesMainStatementKeyword(string sql, SqlStatementKind expected)
    {
        var kind = SqlStatementGuard.Classify(sql);

        Assert.Equal(expected, kind);
    }

    [Fact]
    public void Classify_KeywordInsideStringLiteral_IgnoresLiteral()
    {
        var kind = SqlStatementGuard.Classify("'DELETE' || 'x'");

        Assert.Equal(SqlStatementKind.Unknown, kind);
    }

    [Fact]
    public void Classify_NullSql_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => SqlStatementGuard.Classify(null!));
    }

    [Theory]
    [InlineData("SELECT 1;")]
    [InlineData("SELECT 1; -- trailing comment")]
    [InlineData("SELECT 1 /* end */;\n  ")]
    [InlineData("SELECT ';' AS semi")]
    [InlineData("SELECT \"a;b\" FROM t")]
    [InlineData("SELECT 'it''s; fine'")]
    [InlineData("SELECT 1 -- a; b")]
    [InlineData("SELECT 1 /* a; b */")]
    public void ContainsMultipleStatements_SingleStatement_ReturnsFalse(string sql)
    {
        var result = SqlStatementGuard.ContainsMultipleStatements(sql);

        Assert.False(result);
    }

    [Theory]
    [InlineData("SELECT 1; SELECT 2")]
    [InlineData("SELECT 1;;")]
    [InlineData("SELECT 1; DROP TABLE t;")]
    [InlineData("SELECT 'a' ; ; DELETE FROM t")]
    public void ContainsMultipleStatements_SecondStatement_ReturnsTrue(string sql)
    {
        var result = SqlStatementGuard.ContainsMultipleStatements(sql);

        Assert.True(result);
    }

    [Theory]
    [InlineData("SELECT * FROM users")]
    [InlineData("WITH c AS (SELECT 1) SELECT * FROM c")]
    [InlineData("SELECT 'DELETE FROM t' AS text")]
    [InlineData("SELECT \"update\" FROM t")]
    [InlineData("SELECT [order] FROM [dbo].[Orders]")]
    [InlineData("SELECT `order` FROM `orders`")]
    [InlineData("SELECT 'it''s' AS quoted")]
    [InlineData("SELECT 1 -- DROP TABLE t")]
    [InlineData("SELECT 1 /* INSERT INTO t */")]
    [InlineData("SELECT $1, $2")]
    [InlineData("SELECT replace(name, 'a', 'b') FROM t")]
    [InlineData("SELECT 1;")]
    [InlineData("EXPLAIN QUERY PLAN SELECT * FROM t")]
    [InlineData("PRAGMA table_list")]
    [InlineData("PRAGMA table_info")]
    [InlineData("PRAGMA index_list")]
    [InlineData("PRAGMA journal_mode")]
    [InlineData("PRAGMA main.table_info")]
    [InlineData("PRAGMA temp.table_xinfo")]
    public void IsReadOnly_ReadStatement_ReturnsTrue(string sql)
    {
        var result = SqlStatementGuard.IsReadOnly(sql);

        Assert.True(result);
    }

    [Theory]
    [InlineData("INSERT INTO t VALUES (1)")]
    [InlineData("UPDATE t SET a = 1")]
    [InlineData("DELETE FROM t")]
    [InlineData("DROP TABLE t")]
    [InlineData("SELECT * INTO new_table FROM t")]
    [InlineData("SELECT * FROM t FOR UPDATE")]
    [InlineData("SELECT * FROM t FOR SHARE")]
    [InlineData("SELECT * FROM t FOR NO KEY UPDATE")]
    [InlineData("SELECT * FROM t LOCK IN SHARE MODE")]
    [InlineData("SELECT 1; DROP TABLE t")]
    [InlineData("SELECT 1; SELECT 2")]
    [InlineData("WITH d AS (DELETE FROM t RETURNING *) SELECT * FROM d")]
    [InlineData("EXPLAIN ANALYZE DELETE FROM t")]
    [InlineData("EXPLAIN (ANALYZE) UPDATE t SET a = 1")]
    [InlineData("PRAGMA journal_mode = DELETE")]
    [InlineData("PRAGMA optimize")]
    [InlineData("PRAGMA wal_checkpoint")]
    [InlineData("PRAGMA incremental_vacuum")]
    [InlineData("PRAGMA shrink_memory")]
    [InlineData("PRAGMA integrity_check")]
    [InlineData("PRAGMA main.optimize")]
    [InlineData("")]
    [InlineData("   ")]
    public void IsReadOnly_WriteOrAmbiguousStatement_ReturnsFalse(string sql)
    {
        var result = SqlStatementGuard.IsReadOnly(sql);

        Assert.False(result);
    }

    [Theory]
    [InlineData("SELECT 'unterminated")]
    [InlineData("SELECT 1 /* never closed")]
    [InlineData("SELECT 1 /*! ; DROP TABLE t */")]
    [InlineData("SELECT 1 /* a /* b */ ; DROP TABLE t */")]
    [InlineData("SELECT 1 --; DROP TABLE t")]
    [InlineData("SELECT 'C:\\' ; DROP TABLE t; --'")]
    [InlineData("SELECT E'\\'' ; DROP TABLE t --'")]
    [InlineData("SELECT $$ it's $$; DROP TABLE t")]
    [InlineData("SELECT $body$ x $body$")]
    [InlineData("SELECT [unterminated")]
    public void IsReadOnly_AmbiguousLexicalForm_ReturnsFalse(string sql)
    {
        var result = SqlStatementGuard.IsReadOnly(sql);

        Assert.False(result);
    }

    [Fact]
    public void EnsureAllowed_ReadStatementWithoutWrites_DoesNotThrow()
    {
        SqlStatementGuard.EnsureAllowed("SELECT 1", allowWrites: false);
    }

    [Fact]
    public void EnsureAllowed_WriteStatementWithoutWrites_ThrowsInvalidOperationException()
    {
        Assert.Throws<InvalidOperationException>(() => SqlStatementGuard.EnsureAllowed("DELETE FROM t", allowWrites: false));
    }

    [Fact]
    public void EnsureAllowed_WriteStatementWithWrites_DoesNotThrow()
    {
        SqlStatementGuard.EnsureAllowed("DELETE FROM t", allowWrites: true);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void EnsureAllowed_EmptySql_ThrowsArgumentException(string? sql)
    {
        Assert.ThrowsAny<ArgumentException>(() => SqlStatementGuard.EnsureAllowed(sql!, allowWrites: true));
    }

    [Theory]
    [InlineData("SELECT 1")]
    [InlineData("  select * from t")]
    [InlineData("WITH x AS (SELECT 1) SELECT * FROM x")]
    [InlineData("EXPLAIN SELECT 1")]
    [InlineData("-- comment\nSELECT 1")]
    [InlineData("/* block */ SELECT 1")]
    [InlineData("VALUES (1)")]
    [InlineData("SHOW TABLES")]
    public void Classify_ReadStatements_ReturnsRead(string sql)
    {
        var kind = SqlStatementGuard.Classify(sql);

        Assert.Equal(SqlStatementKind.Read, kind);
    }

    [Theory]
    [InlineData("INSERT INTO t VALUES (1)")]
    [InlineData("UPDATE t SET a = 1")]
    [InlineData("DELETE FROM t")]
    [InlineData("MERGE INTO t USING s ON 1 = 1")]
    [InlineData("REPLACE INTO t VALUES (1)")]
    [InlineData("TRUNCATE t")]
    [InlineData("WITH x AS (SELECT 1) INSERT INTO t SELECT * FROM x")]
    [InlineData("PRAGMA journal_mode = WAL")]
    [InlineData("EXEC sp_who")]
    public void Classify_WriteStatements_ReturnsWrite(string sql)
    {
        var kind = SqlStatementGuard.Classify(sql);

        Assert.Equal(SqlStatementKind.Write, kind);
    }

    [Theory]
    [InlineData("CREATE TABLE t (a INT)")]
    [InlineData("ALTER TABLE t ADD COLUMN b INT")]
    [InlineData("DROP TABLE t")]
    [InlineData("GRANT SELECT ON t TO u")]
    [InlineData("ATTACH DATABASE 'x.db' AS x")]
    [InlineData("VACUUM")]
    public void Classify_DdlStatements_ReturnsDdl(string sql)
    {
        var kind = SqlStatementGuard.Classify(sql);

        Assert.Equal(SqlStatementKind.Ddl, kind);
    }

    [Theory]
    [InlineData("FOO BAR")]
    [InlineData("123")]
    [InlineData(";")]
    public void Classify_Garbage_ReturnsUnknown(string sql)
    {
        var kind = SqlStatementGuard.Classify(sql);

        Assert.Equal(SqlStatementKind.Unknown, kind);
    }

    [Theory]
    [InlineData("SELECT ';' FROM t")]
    [InlineData("SELECT 'it''s; fine'")]
    [InlineData("SELECT \"a;b\" FROM t")]
    public void ContainsMultipleStatements_SemicolonInStringLiteral_ReturnsFalse(string sql)
    {
        var result = SqlStatementGuard.ContainsMultipleStatements(sql);

        Assert.False(result);
    }

    [Theory]
    [InlineData("SELECT 1 -- ; DROP TABLE t")]
    [InlineData("SELECT 1 /* ; */")]
    public void ContainsMultipleStatements_SemicolonInComment_ReturnsFalse(string sql)
    {
        var result = SqlStatementGuard.ContainsMultipleStatements(sql);

        Assert.False(result);
    }

    [Theory]
    [InlineData("SELECT 1;")]
    [InlineData("SELECT 1;   \n-- done")]
    public void ContainsMultipleStatements_TrailingSemicolon_ReturnsFalse(string sql)
    {
        var result = SqlStatementGuard.ContainsMultipleStatements(sql);

        Assert.False(result);
    }

    [Theory]
    [InlineData("SELECT 1; DROP TABLE t")]
    [InlineData("SELECT 1;SELECT 2")]
    public void ContainsMultipleStatements_TwoStatements_ReturnsTrue(string sql)
    {
        var result = SqlStatementGuard.ContainsMultipleStatements(sql);

        Assert.True(result);
    }

    [Theory]
    [InlineData("SELECT * FROM t FOR UPDATE")]
    [InlineData("SELECT * FROM t FOR SHARE")]
    public void IsReadOnly_SelectForUpdate_ReturnsFalse(string sql)
    {
        var result = SqlStatementGuard.IsReadOnly(sql);

        Assert.False(result);
    }

    [Fact]
    public void IsReadOnly_SelectInto_ReturnsFalse()
    {
        var result = SqlStatementGuard.IsReadOnly("SELECT * INTO new_table FROM t");

        Assert.False(result);
    }

    [Fact]
    public void IsReadOnly_PlainSelect_ReturnsTrue()
    {
        var result = SqlStatementGuard.IsReadOnly("SELECT * FROM t");

        Assert.True(result);
    }

    [Fact]
    public void IsReadOnly_SelectThenDrop_ReturnsFalse()
    {
        var result = SqlStatementGuard.IsReadOnly("SELECT 1; DROP TABLE t");

        Assert.False(result);
    }

    [Fact]
    public void EnsureAllowed_WriteWithoutAllowWrites_ThrowsInvalidOperationException()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => SqlStatementGuard.EnsureAllowed("DELETE FROM t", allowWrites: false));

        Assert.Contains("read-only", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void EnsureAllowed_WriteWithAllowWrites_DoesNotThrow()
    {
        var exception = Record.Exception(() => SqlStatementGuard.EnsureAllowed("DELETE FROM t", allowWrites: true));

        Assert.Null(exception);
    }

    [Fact]
    public void EnsureAllowed_ReadWithoutAllowWrites_DoesNotThrow()
    {
        var exception = Record.Exception(() => SqlStatementGuard.EnsureAllowed("SELECT * FROM t", allowWrites: false));

        Assert.Null(exception);
    }

    [Theory]
    [InlineData("   ")]
    [InlineData("\t\n")]
    public void EnsureAllowed_Whitespace_ThrowsArgumentException(string sql)
    {
        Assert.Throws<ArgumentException>(() => SqlStatementGuard.EnsureAllowed(sql, allowWrites: false));
    }

    [Fact]
    public void Classify_UnterminatedStringLiteral_DoesNotThrow()
    {
        var kind = SqlStatementGuard.Classify("SELECT 'abc");

        Assert.Equal(SqlStatementKind.Unknown, kind);
    }

    [Theory]
    // Writes hidden behind WITH, SELECT ... INTO, REPLACE, mixed case and unicode separators.
    [InlineData("WITH x AS (SELECT 1) DELETE FROM t", false)]
    [InlineData("WITH x AS (SELECT 1) INSERT INTO t SELECT * FROM x", false)]
    [InlineData("WITH x AS (SELECT '(' AS a) SELECT * FROM x", true)]
    [InlineData("WITH x AS (SELECT '))((' AS a) DELETE FROM t", false)]
    [InlineData("WITH x AS (WITH y AS (SELECT ')(') SELECT * FROM y) DELETE FROM x", false)]
    [InlineData("WITH x AS (WITH y AS (SELECT ')(') SELECT * FROM y) SELECT * FROM x", true)]
    [InlineData("SELECT * INTO new_t FROM t", false)]
    [InlineData("REPLACE INTO t VALUES(1)", false)]
    [InlineData("InSeRt INTO t VALUES (1)", false)]
    [InlineData("INSERT\u00A0INTO t VALUES (1)", false)]
    [InlineData("SELECT\u00A0*\u00A0FROM\u00A0t", true)]
    // Comment tricks. Nested and MySQL-executable comments, and "--" without a following space, are rejected rather than guessed at.
    [InlineData("SELECT 1 -- x\n; DROP TABLE t", false)]
    [InlineData("SELECT 1 /* ; */", true)]
    [InlineData("SELECT 1 /* /* */ */", false)]
    [InlineData("SELECT 1 /*!50000 DROP */", false)]
    [InlineData("SELECT 1 --x", false)]
    // Quoting tricks.
    [InlineData("SELECT 'it''s' AS quoted", true)]
    [InlineData("SELECT 'it''' ; DROP TABLE t", false)]
    [InlineData("SELECT 'unterminated", false)]
    [InlineData("SELECT [DROP] FROM t", true)]
    [InlineData("SELECT `a;b` FROM t", true)]
    [InlineData("SELECT $$ x $$", false)]
    // Statement separators.
    [InlineData("SELECT 1;", true)]
    [InlineData("SELECT 1;;", false)]
    [InlineData("SELECT 1; SELECT 2", false)]
    // Locking clauses. "for_update" is one identifier, not the FOR UPDATE clause.
    [InlineData("SELECT * FROM t FOR UPDATE", false)]
    [InlineData("SELECT for_update FROM t", true)]
    // Identifiers that contain statement keywords.
    [InlineData("SELECT updated_at FROM insert_log", true)]
    [InlineData("WITH insert_log AS (SELECT 1) SELECT * FROM insert_log", true)]
    // Current behaviour, false positive: HasStatementKeyword rejects unquoted non-reserved words that match a statement keyword.
    // A separate fix should accept these; they are pinned here so a change in behaviour is noticed.
    [InlineData("SELECT call FROM calls", false)] // FALSE POSITIVE: column named "call"
    [InlineData("SELECT copy FROM t", false)] // FALSE POSITIVE: column named "copy"
    [InlineData("SELECT merge FROM t", false)] // FALSE POSITIVE: column named "merge"
    [InlineData("SELECT exec FROM t", false)] // FALSE POSITIVE: column named "exec"
    public void IsReadOnly_TrickyInput_MatchesExpected(string sql, bool expected)
    {
        var result = SqlStatementGuard.IsReadOnly(sql);

        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData("WITH x AS (SELECT 1) DELETE FROM t", SqlStatementKind.Write)]
    [InlineData("WITH x AS (SELECT 1) INSERT INTO t SELECT * FROM x", SqlStatementKind.Write)]
    [InlineData("InSeRt INTO t VALUES (1)", SqlStatementKind.Write)]
    [InlineData("INSERT\u00A0INTO t VALUES (1)", SqlStatementKind.Write)]
    // Classify reads only the leading keyword, so INTO and the second statement are IsReadOnly's job.
    [InlineData("SELECT * INTO new_t FROM t", SqlStatementKind.Read)]
    [InlineData("SELECT 1 -- x\n; DROP TABLE t", SqlStatementKind.Read)]
    [InlineData("/*!50000 DROP */ SELECT 1", SqlStatementKind.Unknown)]
    [InlineData("SELECT $$ x $$", SqlStatementKind.Unknown)]
    public void Classify_TrickyInput_ReturnsExpectedKind(string sql, SqlStatementKind expected)
    {
        var kind = SqlStatementGuard.Classify(sql);

        Assert.Equal(expected, kind);
    }
}
