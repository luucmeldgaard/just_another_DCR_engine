using DCR.Server;

/* Runs the DCR program without a UI, in a console or in Docker.
 *
 * Events from outside (Siddhi) start and drive the graphs, and everything that
 * is executed is sent back to Siddhi. See DcrProgram.cs for the API.
 *
 * The WPF app (DCR) starts the same program with its window on top. Only
 * one of them can run at a time, since they listen on the same port.
 */

DcrProgram program = DcrProgram.Start(new LockGate());
if (program.StartError is not null)
{
    Console.Error.WriteLine($"The DCR program could not listen on {program.Url}: {program.StartError}");
    return 1;
}

Console.WriteLine($"DCR program is running without a UI. Events are received on {program.Url}/events");
Console.WriteLine($"Executed activities are sent to {program.SiddhiUrl}");
program.WaitForShutdown();
return 0;
