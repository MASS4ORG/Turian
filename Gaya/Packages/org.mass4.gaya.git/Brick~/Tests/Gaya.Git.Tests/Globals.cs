global using System.Diagnostics;
global using System.Numerics;
global using Gaya.Host;
global using Gaya.Sdk;
global using Gaya.Tests;
global using Guinevere;
global using Microsoft.Extensions.DependencyInjection;
global using Microsoft.Extensions.Logging;
global using Microsoft.Extensions.Logging.Abstractions;
global using NSubstitute;
global using SkiaSharp;
global using Xunit;
global using GMouseButton = Guinevere.MouseButton;

// Test classes run in parallel; those sharing process-wide state opt into the serial SerialTests collection.
[assembly: Xunit.v3.Parallelization(Mode = Xunit.Sdk.ParallelMode.Collections)]
