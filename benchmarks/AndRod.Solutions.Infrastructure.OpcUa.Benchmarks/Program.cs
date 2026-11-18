using BenchmarkDotNet.Running;

// Run in Release, e.g.:
//   dotnet run -c Release --project benchmarks/AndRod.Solutions.Infrastructure.OpcUa.Benchmarks -- --filter '*'
// Add "--job short" for a quick, less precise run.
BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args);
