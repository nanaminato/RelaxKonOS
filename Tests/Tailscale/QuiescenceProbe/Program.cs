using System;

if (args is not ["--quiescence-probe"] || !Console.IsInputRedirected || !Console.IsOutputRedirected)
    return 2;

Console.WriteLine("quiescence-ready");
return Console.ReadLine() == "stop" ? 0 : 1;
