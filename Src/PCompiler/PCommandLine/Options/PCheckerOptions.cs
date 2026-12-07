// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using LanguageExt;
using PChecker.Configuration;
using PChecker.IO.Debugging;
using Plang.Parser;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Plang.Options
{
    public sealed class PCheckerOptions
    {
        /// <summary>
        /// The accepted values for <c>--mode</c>. Both the parser's allowed-values list and
        /// the exhaustive input domain of <see cref="ParseCheckerMode"/>; the two must stay
        /// in sync (an allowed-but-unmapped mode would be rejected at runtime).
        /// </summary>
        internal static readonly string[] CheckerModes = { "bugfinding", "pex" };

        internal static readonly string[] MonitorGuidedPredictors = { "exact", "null" };

        private const string MonitorGuidedFeedbackBoundaryOption = "sch-monitorguidedfeedback-boundary";
        private const string MonitorGuidedFeedbackGuidanceOption = "sch-monitorguidedfeedback-guidance";

        private static readonly IReadOnlyDictionary<string, MonitorGuidedFeedbackBoundaryMode> MonitorGuidedFeedbackBoundaries =
            new Dictionary<string, MonitorGuidedFeedbackBoundaryMode>(StringComparer.OrdinalIgnoreCase)
            {
                ["best-prefix"] = MonitorGuidedFeedbackBoundaryMode.BestPrefix,
                ["random-best-prefix"] = MonitorGuidedFeedbackBoundaryMode.RandomBestPrefix,
                ["random-execution"] = MonitorGuidedFeedbackBoundaryMode.RandomExecution
            };

        internal static MonitorGuidedPredictorType ParseMonitorGuidedPredictor(string predictor)
        {
            switch (predictor.ToLowerInvariant())
            {
                case "exact":
                    return MonitorGuidedPredictorType.Exact;
                case "null":
                    return MonitorGuidedPredictorType.Null;
                default:
                    throw new Exception($"Invalid monitor-guided predictor '{predictor}'.");
            }
        }

        /// <summary>
        /// Maps a <c>--mode</c> value to its <see cref="CheckerMode"/>. Throws if the mode is
        /// not one of <see cref="CheckerModes"/>.
        /// </summary>
        internal static CheckerMode ParseCheckerMode(string mode)
        {
            switch (mode.ToLowerInvariant())
            {
                case "bugfinding":
                    return CheckerMode.BugFinding;
                case "pex":
                    return CheckerMode.PEx;
                default:
                    throw new Exception($"Invalid checker mode '{mode}'.");
            }
        }

        /// <summary>
        /// The accepted values for <c>--inbox-type</c>.
        /// </summary>
        internal static readonly string[] InboxTypes = { "eventqueue", "eventset" };

        /// <summary>
        /// Maps a <c>--inbox-type</c> value to its <see cref="InboxType"/>. Throws if the mode is
        /// not one of <see cref="InboxTypes"/>.
        /// </summary>
        internal static InboxType ParseInboxType(string type)
        {
            switch (type.ToLowerInvariant())
            {
                case "eventqueue":
                    return InboxType.EventQueue;
                case "eventset":
                    return InboxType.EventSet;
                default:
                    throw new Exception($"Invalid inbox type '{type}'.");
            }
        }

        internal static readonly string[] StrategyOptions = 
            { 
                "sch-random", 
                "sch-pos",
                "sch-feedbackpos",
                "sch-feedback",
                "sch-monitorguided",
                "sch-monitorguidedfeedback",
                "sch-probabilistic",
                "sch-pct",
                "sch-fairpct",
                "sch-feedbackpct",
                "sch-rl",
                "sch-pex",
                "replay"
            };

        /// <summary>
        /// The command line parser to use.
        /// </summary>
        private readonly CommandLineArgumentParser Parser;

        /// <summary>
        /// Initializes a new instance of the <see cref="PCheckerOptions"/> class.
        /// </summary>
        public PCheckerOptions()
        {
            Parser = new CommandLineArgumentParser("p check",
                "The P checker enables systematic exploration of a specified P test case, it generates " +
                "a reproducible bug-trace if a bug is found, and also allows replaying a bug-trace.");

            var basicOptions = Parser.GetOrCreateGroup("Basic", "Basic options");
            basicOptions.AddPositionalArgument("path", "Path to the compiled file to check for correctness (*.dll)."+
                                                       " If this option is not passed, the compiler searches for a *.dll file in the current folder").IsRequired = false;
            var modes = basicOptions.AddArgument("mode", "md", "Checker mode to use. Can be bugfinding or pex. If this option is not passed, bugfinding mode is used as default");
            modes.AllowedValues = CheckerModes.ToList();
            basicOptions.AddArgument("testcase", "tc", "Test case to explore");
            basicOptions.AddArgument("pproj", "pp",
                "P project file (*.pproj) used to locate compiled output and analyze monitors");
            // basicOptions.AddArgument("smoke-testing", "tsmoke",
            //     "Smoke test the program by running the checker on all the test cases", typeof(bool));
            basicOptions.AddArgument("list-tests", null, "List all test cases and exit.", typeof(bool));

            var basicGroup = Parser.GetOrCreateGroup("Basic", "Basic options");
            basicGroup.AddArgument("timeout", "t", "Timeout in seconds (disabled by default)", typeof(uint));
            basicGroup.AddArgument("memout", "m", "Memory limit in Giga bytes (disabled by default)", typeof(double));
            basicGroup.AddArgument("outdir", "o", "Dump output to directory (absolute or relative path)");
            basicGroup.AddArgument("verbose", "v", "Enable verbose log output during exploration", typeof(bool));
            basicGroup.AddArgument("debug", "d", "Enable debugging", typeof(bool)).IsHidden = true;

            var exploreGroup = Parser.GetOrCreateGroup("explore", "Systematic exploration options");
            exploreGroup.AddArgument("iterations", "i", "Number of schedules to explore", typeof(uint)).IsHidden = true;
            exploreGroup.AddArgument("schedules", "s", "Number of schedules to explore", typeof(uint));
            exploreGroup.AddArgument("max-steps", "ms", @"Max scheduling steps to be explored during systematic exploration (by default 10,000 unfair and 100,000 fair steps). You can provide one or two unsigned integer values", typeof(uint)).IsMultiValue = true;
            exploreGroup.AddArgument("fail-on-maxsteps", null, "Consider it a bug if the test hits the specified max-steps", typeof(bool));
            exploreGroup.AddArgument("liveness-temperature-threshold", null, "Specify the liveness temperature threshold is the liveness temperature value that triggers a liveness bug", typeof(uint)).IsHidden = true;

            var schedulingGroup = Parser.GetOrCreateGroup("scheduling", "Search prioritization options");
            schedulingGroup.AddArgument("sch-random", null, "Choose the random scheduling strategy (this is the default)", typeof(bool));
            schedulingGroup.AddArgument("sch-feedback", null, "Choose the random scheduling strategy with feedback mutation", typeof(bool));

            schedulingGroup.AddArgument("sch-feedbackpct", null, "Choose the PCT scheduling strategy with feedback mutation", typeof(uint));
            schedulingGroup.AddArgument("sch-feedbackpos", null,
                "Choose the POS scheduling strategy with feedback mutation", typeof(bool));

            schedulingGroup.AddArgument("sch-probabilistic", "sp", "Choose the probabilistic scheduling strategy with given probability for each scheduling decision where the probability is " +
                                                                   "specified as the integer N in the equation 0.5 to the power of N.  So for N=1, the probability is 0.5, for N=2 the probability is 0.25, N=3 you get 0.125, etc.", typeof(uint));
            schedulingGroup.AddArgument("sch-pct", null, "Choose the PCT scheduling strategy with given maximum number of priority switch points", typeof(uint));
            schedulingGroup.AddArgument("sch-pos", null, "Choose the POS scheduling strategy", typeof(bool));
            schedulingGroup.AddArgument("sch-fairpct", null, "Choose the fair PCT scheduling strategy with given maximum number of priority switch points", typeof(uint));
            schedulingGroup.AddArgument("sch-rl", null, "Choose the reinforcement learning (RL) scheduling strategy", typeof(bool)).IsHidden = true;
            schedulingGroup.AddArgument("sch-monitorguided", null, "Choose the random scheduling strategy with monitor guidance", typeof(bool));
            schedulingGroup.AddArgument("sch-monitorguidedfeedback", null,
                "Choose monitor-guided feedback scheduling for a P test with one monitor", typeof(bool));
            schedulingGroup.AddArgument(MonitorGuidedFeedbackBoundaryOption, null,
                "Choose the mutation boundary for --sch-monitorguidedfeedback " +
                "(best-prefix, random-best-prefix, or random-execution; default: random-execution)")
                .AllowedValues = MonitorGuidedFeedbackBoundaries.Keys.ToList();
            schedulingGroup.AddArgument(MonitorGuidedFeedbackGuidanceOption, null,
                "Choose sequence (default) or automaton guidance for --sch-monitorguidedfeedback")
                .AllowedValues = new List<string> { "sequence", "automaton" };

            var predictors = schedulingGroup.AddArgument("sch-monitorguided-predictor", null,
                "Choose the monitor-guided predictor (exact or null; default: exact)");
            predictors.AllowedValues = MonitorGuidedPredictors.ToList();

            var schPEx = schedulingGroup.AddArgument("sch-pex", null, "Choose the scheduling strategy for PEx mode (options: random, dfs). (default: random)");
            schPEx.AllowedValues = new List<string>() { "random", "dfs", "astar" };

            var replayOptions = Parser.GetOrCreateGroup("replay", "Replay and debug options");
            replayOptions.AddArgument("replay", "r", "Schedule file to replay");

            var advancedGroup = Parser.GetOrCreateGroup("advanced", "Advanced options");
            advancedGroup.AddArgument("explore", null, "Keep testing until the bound (e.g. schedule or time) is reached", typeof(bool));
            advancedGroup.AddArgument("seed", null, "Specify the random value generator seed", typeof(uint));
            advancedGroup.AddArgument("graph-bug", null, "Output a DGML graph of the schedule that found a bug", typeof(bool));
            advancedGroup.AddArgument("graph", null, "Output a DGML graph of all test schedules whether a bug was found or not", typeof(bool));
            advancedGroup.AddArgument("xml-trace", null, "Specify a filename for XML runtime log output to be written to", typeof(bool));
            advancedGroup.AddArgument("jvm-args", null, "Specify a concatenated list of JVM arguments to pass, each starting with a colon").IsHidden = true;
            advancedGroup.AddArgument("checker-args", null, "Specify a concatenated list of additional checker arguments to pass, each starting with a colon").IsHidden = true;
            advancedGroup.AddArgument("psym-args", null, "Specify a concatenated list of additional PSym-specific arguments to pass, each starting with a colon").IsHidden = true;
            var inboxTypes = advancedGroup.AddArgument("inbox-type", null, "Specify the event inbox type for state machines. Options are eventqueue (default) or eventset", typeof(string));
            inboxTypes.IsHidden = true;
            inboxTypes.AllowedValues = InboxTypes.ToList();
        }

        /// <summary>
        /// Parses the command line options and returns a checkerConfiguration.
        /// </summary>
        /// <returns>The CheckerConfiguration object populated with the parsed command line options.</returns>
        public CheckerConfiguration Parse(string[] args)
        {
            var configuration = CheckerConfiguration.Create();
            try
            {
                var result = Parser.ParseArguments(args);
                // if there are no --pproj or --pfiles arguments, then search for a pproj file locally and load it
                ProjectFileLocator.FindLocalPProject(result);

                // load pproj file first
                var projectFilePath = UpdateConfigurationWithPProjectFile(
                    configuration, 
                    result);

                foreach (var arg in result)
                {
                    UpdateConfigurationWithParsedArgument(configuration, arg);
                }

                var feedbackOption = result.FirstOrDefault(arg => arg.LongName == MonitorGuidedFeedbackBoundaryOption ||
                    arg.LongName == MonitorGuidedFeedbackGuidanceOption);
                if (configuration.SchedulingStrategy != StrategyType.MonitorGuidedFeedback && feedbackOption != null)
                {
                    throw new ArgumentException($"The --{feedbackOption.LongName} option requires --sch-monitorguidedfeedback.");
                }

                CreateCompilerConfigIfNecessary(configuration, projectFilePath);

                // if P compiled file is not set, then search for the compiled dll/jar file locally
                FindLocalPCompiledFile(configuration);

                SanitizeConfiguration(configuration);

            }
            catch (CommandLineException ex)
            {
                if ((from arg in ex.Result where arg.LongName == "version" select arg).Any())
                {
                    WriteVersion();
                    Environment.Exit(1);
                }
                else
                {
                    Parser.PrintHelp(Console.Out);
                    Error.ReportAndExit(ex.Message);
                }
            }
            catch (Exception ex)
            {
                Parser.PrintHelp(Console.Out);
                Error.ReportAndExit(ex.Message);
            }

            return configuration;
        }

        /// <summary>
        /// Updates the checker configuration with the specified P project file.
        /// </summary>
        /// <returns>The project file path used.</returns>
        private static string UpdateConfigurationWithPProjectFile(CheckerConfiguration configuration, List<CommandLineArgument> result)
        {
            string projectFilePath = null;
            foreach (var option in result)
            {
                switch (option.LongName)
                {
                    case "pproj":
                    {
                        projectFilePath = (string)option.Value;
                        new ParsePProjectFile().ParseProjectFileForChecker(projectFilePath, configuration);
                        return projectFilePath;
                    }
                        
                }
            }

            return projectFilePath;
        }

        /// <summary>
        /// Updates the checkerConfiguration with the specified parsed argument.
        /// </summary>
        private static void UpdateConfigurationWithParsedArgument(CheckerConfiguration checkerConfiguration, CommandLineArgument option)
        {
            if (StrategyOptions.Contains(option.LongName))
            {
                ParseStrategyArgument(checkerConfiguration, option);
                return;
            }

            switch (option.LongName)
            {
                case MonitorGuidedFeedbackGuidanceOption:
                    checkerConfiguration.MonitorGuidedFeedbackGuidance =
                        Enum.Parse<MonitorGuidanceType>((string)option.Value, ignoreCase: true);
                    break;
                case MonitorGuidedFeedbackBoundaryOption:
                    checkerConfiguration.MonitorGuidedFeedbackBoundary = MonitorGuidedFeedbackBoundaries[(string)option.Value];
                    break;
                case "sch-monitorguided-predictor":
                    checkerConfiguration.MonitorGuidedPredictor = ParseMonitorGuidedPredictor((string)option.Value);
                    checkerConfiguration.IsMonitorGuidedPredictorSpecified = true;
                    break;
                case "outdir":
                    checkerConfiguration.OutputPath = (string)option.Value;
                    break;
                case "verbose":
                    checkerConfiguration.IsVerbose = true;
                    break;
                case "debug":
                    checkerConfiguration.EnableDebugging = true;
                    Debug.IsEnabled = true;
                    break;
                case "timeout":
                    checkerConfiguration.Timeout = (int)(uint)option.Value;
                    if (checkerConfiguration.TestingIterations == 1)
                    {
                        checkerConfiguration.TestingIterations = 0;
                    }
                    break;
                case "memout":
                    checkerConfiguration.MemoryLimit = (double)option.Value;
                    break;
                case "path":
                    checkerConfiguration.AssemblyToBeAnalyzed = (string)option.Value;
                    break;
                case "mode":
                    checkerConfiguration.Mode = ParseCheckerMode((string)option.Value);
                    break;
                case "testcase":
                    checkerConfiguration.TestCaseName = (string)option.Value;
                    break;
                case "list-tests":
                    checkerConfiguration.ListTestCases = true;
                    break;
                case "seed":
                    checkerConfiguration.RandomGeneratorSeed = (uint)option.Value;
                    break;
                case "iterations":
                case "schedules":
                    checkerConfiguration.TestingIterations = (int)(uint)option.Value;
                    break;
                case "graph":
                    checkerConfiguration.IsDgmlGraphEnabled = true;
                    checkerConfiguration.IsDgmlBugGraph = false;
                    break;
                case "graph-bug":
                    checkerConfiguration.IsDgmlGraphEnabled = true;
                    checkerConfiguration.IsDgmlBugGraph = true;
                    break;
                case "xml-trace":
                    checkerConfiguration.IsXmlLogEnabled = true;
                    break;
                case "explore":
                    checkerConfiguration.PerformFullExploration = true;
                    break;
                case "max-steps":
                {
                    var values = (uint[])option.Value;
                    if (values.Length > 2)
                    {
                        Error.CheckerReportAndExit("Invalid number of options supplied via '--max-steps'.");
                    }

                    var i = values[0];
                    uint j;
                    if (values.Length == 2)
                    {
                        j = values[1];
                        checkerConfiguration.UserExplicitlySetMaxFairSchedulingSteps = true;
                    }
                    else
                    {
                        j = 10 * i;
                    }

                    checkerConfiguration.MaxUnfairSchedulingSteps = (int)i;
                    checkerConfiguration.MaxFairSchedulingSteps = (int)j;
                }

                    break;
                case "fail-on-maxsteps":
                    checkerConfiguration.ConsiderDepthBoundHitAsBug = true;
                    break;
                case "jvm-args":
                    checkerConfiguration.JvmArgs = ((string)option.Value).Replace(':', ' ');
                    break;
                case "checker-args":
                case "psym-args":
                    checkerConfiguration.CheckerArgs = ((string)option.Value).Replace(':', ' ');
                    break;
                case "pproj":
                    // do nothing, since already configured through UpdateConfigurationWithPProjectFile
                    break;
                case "inbox-type":
                    checkerConfiguration.InboxType = ParseInboxType((string)option.Value);
                    break;
                default:
                    throw new Exception(string.Format("Unhandled parsed argument: '{0}'", option.LongName));
            }
        }

        /// <summary>
        /// Parses the given strategy argument and updates the checkerConfiguration 
        /// as necessary.
        /// </summary>
        private static void ParseStrategyArgument(
            CheckerConfiguration configuration,
            CommandLineArgument option)
        {
            StrategyType strategyType;

            var strategyOption = option.LongName.ToLowerInvariant();
            switch (strategyOption)
            {
                case "sch-random":
                    strategyType = StrategyType.Random;
                    break;
                case "sch-pos":
                    strategyType = StrategyType.POS;
                    break;
                case "sch-feedbackpos":
                    strategyType = StrategyType.FeedbackPOS;
                    break;
                case "sch-feedback":
                    strategyType = StrategyType.Feedback;
                    break;
                case "sch-monitorguided":
                    strategyType = StrategyType.MonitorGuided;
                    break;
                case "sch-monitorguidedfeedback":
                    strategyType = StrategyType.MonitorGuidedFeedback;
                    break;
                case "sch-probabilistic":
                    strategyType = StrategyType.Probabilistic;
                    break;
                case "sch-pct":
                    strategyType = StrategyType.PCT;
                    break;
                case "sch-fairpct":
                    strategyType = StrategyType.FairPCT;
                    break;
                case "sch-feedbackpct":
                    strategyType = StrategyType.FeedbackPCT;
                    break;
                case "sch-rl":
                    strategyType = StrategyType.RL;
                    break;
                case "sch-pex":
                    var pexStrategy = ((string)option.Value).ToLowerInvariant();
                    strategyType = pexStrategy switch
                    {
                        "random" => StrategyType.Random,
                        "dfs" => StrategyType.DFS,
                        "astar" => StrategyType.AStar,
                        _ => throw new Exception($"Invalid PEx strategy type '{pexStrategy}'."),
                    };
                    break;
                case "replay":
                    strategyType = StrategyType.Replay;
                    break;
                default:
                    throw new Exception($"Invalid strategy type '{strategyOption}'.");
            }

            configuration.SchedulingStrategy = strategyType;

            switch (strategyType)
            {
                case StrategyType.Probabilistic:
                case StrategyType.PCT:
                case StrategyType.FairPCT:
                case StrategyType.FeedbackPCT:
                    configuration.StrategyBound = (int)(uint)option.Value;
                    break;
                case StrategyType.RL:
                    configuration.IsProgramStateHashingEnabled = true;
                    break;
                case StrategyType.Replay:
                    var filename = (string)option.Value;
                    var extension = Path.GetExtension(filename);
                    if (!extension.Equals(".schedule"))
                    {
                        Error.CheckerReportAndExit("Please give a valid schedule file " +
                                                   "'--replay x', where 'x' has extension '.schedule'.");
                    }

                    configuration.ScheduleFile = filename;
                    configuration.EnableColoredConsoleOutput = true;
                    configuration.DisableEnvironmentExit = false;
                    break;
            }
        }

        private static void WriteVersion()
        {
            Console.WriteLine("Version: {0}", typeof(PCheckerOptions).Assembly.GetName().Version);
        }

        /// <summary>
        /// Checks the checkerConfiguration for errors and performs post-processing updates.
        /// </summary>
        private static void SanitizeConfiguration(CheckerConfiguration checkerConfiguration)
        {
            if (checkerConfiguration.IsMonitorGuidedPredictorSpecified &&
                checkerConfiguration.SchedulingStrategy != StrategyType.MonitorGuided)
            {
                throw new Exception("The --sch-monitorguided-predictor option requires --sch-monitorguided.");
            }

            if (checkerConfiguration.LivenessTemperatureThreshold == 0 &&
                checkerConfiguration.MaxFairSchedulingSteps > 0)
            {
                checkerConfiguration.LivenessTemperatureThreshold = checkerConfiguration.MaxFairSchedulingSteps / 2;
            }

            if (checkerConfiguration.MaxFairSchedulingSteps < checkerConfiguration.MaxUnfairSchedulingSteps)
            {
                Error.CheckerReportAndExit("For the option '--max-steps N[,M]', please make sure that M >= N.");
            }

            // the output directory correctly
            checkerConfiguration.SetOutputDirectory();
        }

        private static void CreateCompilerConfigIfNecessary(CheckerConfiguration configuration, string projectFile)
        {
            if (configuration.SchedulingStrategy is StrategyType.MonitorGuided or StrategyType.MonitorGuidedFeedback)
            {
                if (configuration.SchedulingStrategy == StrategyType.MonitorGuidedFeedback &&
                    configuration.Mode != CheckerMode.BugFinding)
                {
                    Error.CheckerReportAndExit("--sch-monitorguidedfeedback requires bugfinding mode.");
                    return;
                }

                if (projectFile == null)
                {
                    Error.CheckerReportAndExit(
                        "Monitor-guided strategy requires a .pproj file.");
                    return;
                }

                // Construct compiler configuration for monitor-guided strategy.
                new ParsePProjectFile().ParseProjectFileForCompiler(
                    projectFile,
                    out var compilerConfig);
                configuration.CompilerConfig = compilerConfig;
            }
        }

        private static void FindLocalPCompiledFile(CheckerConfiguration checkerConfiguration)
        {
            if (checkerConfiguration.AssemblyToBeAnalyzed == string.Empty)
            {
                CommandLineOutput.WriteInfo($".. Searching for a P compiled file locally in folder {checkerConfiguration.PCompiledPath}");
                var pathSep = Path.DirectorySeparatorChar;

                string filePattern =  checkerConfiguration.Mode switch
                {
                    CheckerMode.BugFinding => "*.dll",
                    CheckerMode.PEx => "*-jar-with-dependencies.jar",
                    _ => "*.dll"
                };

                var enumerationOptions = new EnumerationOptions();
                enumerationOptions.RecurseSubdirectories = true;
                enumerationOptions.MaxRecursionDepth = 3;

                var files =
                    from file in Directory.GetFiles(checkerConfiguration.PCompiledPath, filePattern, enumerationOptions)
                    let info = new FileInfo(file)
                    where (((info.Attributes & FileAttributes.Hidden) ==0)& ((info.Attributes & FileAttributes.System)==0))
                    select file;

                foreach (var fileName in files)
                {
                    if (checkerConfiguration.Mode == CheckerMode.BugFinding)
                    {
                        if (!fileName.Contains($"PChecker{pathSep}"))
                            continue;
                        if (fileName.EndsWith("PCheckerCore.dll")
                            || fileName.EndsWith("PCSharpRuntime.dll")
                            || fileName.EndsWith($"{pathSep}P.dll")
                            || fileName.EndsWith($"{pathSep}p.dll"))
                            continue;
                    }
                    else if (checkerConfiguration.Mode == CheckerMode.PEx)
                    {
                        if (!fileName.Contains($"PEx{pathSep}"))
                            continue;
                    }
                    else
                    {
                        if (!fileName.Contains($"Java{pathSep}"))
                            continue;
                    }
                    checkerConfiguration.AssemblyToBeAnalyzed = fileName;
                    CommandLineOutput.WriteInfo($".. Found a P compiled file: {checkerConfiguration.AssemblyToBeAnalyzed}");
                    break;
                }

                if (checkerConfiguration.AssemblyToBeAnalyzed == string.Empty)
                {
                    CommandLineOutput.WriteInfo(
                        $".. No P compiled file {filePattern} found in the current folder: {Directory.GetCurrentDirectory()}");
                    Error.CheckerReportAndExit($"Could not find any {filePattern} file.");
                }
            }
        }

    }
}
