// Runs are serialized anyway, but a test that calls hooks outside a run while another test's run
// is active would look like an unmanaged thread to that run. So tests here don't run in parallel.
[assembly: Xunit.v3.Parallelization(Mode = Xunit.Sdk.ParallelMode.None)]
