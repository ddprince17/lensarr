# Pre-release data compatibility

- Before the first public release, do not add migrations, retirement handlers or compatibility shims for historical application data unless explicitly requested by the user.

# Implementation completion

- After development and validation of a feature or bug fix, commit the scoped changes on a feature branch, push it, and create or update a pull/merge request targeting `main` before reporting completion. Do not merge without explicit user authorization.

# C# readability requirements

- Every control-flow body must use explicit braces, including `if`, `else if`, `else`, `for`, `foreach`, `await foreach`, `while`, `do`, `using` statements, `lock` and `fixed`.
- Put opening and closing braces on their own lines (Allman style). Put each statement on its own line. Do not use inline or unbraced control-flow bodies, even for a single statement.
- Exception: auto-properties containing only semicolon `get;`, `set;` or `init;` accessors may be inline, for example `public string Name { get; set; }` or `public required string Name { get; init; }`. Accessors with code or expression bodies do not qualify for this exception. Access modifiers on an otherwise empty accessor are allowed.
- Run `dotnet test tests/DavidHome.Lensarr.Tests --filter FullyQualifiedName~CSharpReadabilityTests` to check the precise exception and expanded-body layout; the general formatter cannot distinguish auto-properties from other inline blocks.
- Apply these rules to production code and test code. Preserve idiomatic `else if` chains and `using var` declarations.
- Keep each C# type in its own matching file.
- Before completing C# changes, run `dotnet format style DavidHome.Lensarr.sln --no-restore --diagnostics IDE0011 IDE2001 --severity info` followed by `dotnet format whitespace DavidHome.Lensarr.sln --no-restore`. Verify both commands with `--verify-no-changes` and run the relevant tests.

# Exception handling requirements

- Never silently discard a caught failure. When recovering and continuing, inject `ILogger<T>` where `T` is the handling class and log the exception with useful operation identifiers. Use the exception argument overload, preserving diagnostic causes and stack traces.
- When propagating a failure, use `throw;` or retain the original exception as `InnerException` in a user-safe wrapper. Let the HTTP or background boundary log it rather than adding redundant catch/log/rethrow blocks.
- Use `IExceptionDiagnostics` before logging provider failures or failures at application boundaries: exception messages can contain credentials. Its sanitized snapshots retain types, causes, error codes and stack traces without retaining the raw exception graph. Never log only `ex.Message`, `ex.GetType()` or `ex.StackTrace` as a substitute for complete exception evidence.
- Keep recoverable catches limited to known failures. Broad catches belong at application boundaries or where durable workflow state must record an uncertain irreversible outcome before rethrowing. Expected cancellation and cache-file races may be logged at Debug level.
