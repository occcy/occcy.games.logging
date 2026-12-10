# Occcy.Games.Logging
 
A small, thread-safe file logger. Log calls are queued and written by a single background task, so they never block the caller, never throw, and keep their order.
 
## Usage
 
```csharp
using Occcy.Games.Logging;
 
Log.Init("game.log");                  // once at startup
Log.WriteInfo("Game started", "Core");
Log.WriteError("Save failed", "IO");
 
Log.Flush();                           // before throwing or exiting
Log.Shutdown();                        // optional, runs automatically on process exit
```
 
## Behaviour
 
- **Append:** `Init` appends to an existing file. Calling `Init` again closes the previous log first.
- **Queue:** each call enqueues one line and returns immediately. One background task writes the lines in order and flushes the file after each batch.
- **Never throws:** if the log file can't be created or written, logging is silently disabled (`IsEnabled == false`). In `DEBUG` builds, `Init` throws on failure.
- **Not initialised:** if `Init` has not been called, all log calls do nothing.

## Installation

``` Shell
dotnet add package Occcy.Games.Logging
```

## License

[BSD 2-Clause License](./LICENSE)
