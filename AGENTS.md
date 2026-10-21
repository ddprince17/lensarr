# C# readability requirements

- Every control-flow body must use explicit braces, including `if`, `else if`, `else`, `for`, `foreach`, `await foreach`, `while`, `do`, `using` statements, `lock` and `fixed`.
- Put opening and closing braces on their own lines (Allman style). Put each statement on its own line. Do not use inline or unbraced control-flow bodies, even for a single statement.
- Exception: auto-properties containing only semicolon `get;`, `set;` or `init;` accessors may be inline, for example `public string Name { get; set; }` or `public required string Name { get; init; }`. Accessors with code or expression bodies do not qualify for this exception. Access modifiers on an otherwise empty accessor are allowed.
- Run `dotnet test tests/DavidHome.MediaLibrary.Reporting.Tests --filter FullyQualifiedName~CSharpReadabilityTests` to check the precise exception and expanded-body layout; the general formatter cannot distinguish auto-properties from other inline blocks.
- Apply these rules to production code and test code. Preserve idiomatic `else if` chains and `using var` declarations.
- Keep each C# type in its own matching file.
- Before completing C# changes, run `dotnet format style DavidHome.MediaLibrary.Reporting.sln --no-restore --diagnostics IDE0011 IDE2001 --severity info` followed by `dotnet format whitespace DavidHome.MediaLibrary.Reporting.sln --no-restore`. Verify both commands with `--verify-no-changes` and run the relevant tests.
