namespace DevMonitor
{
    internal sealed class ProcessUsageReport
    {
        public readonly ProcessGroupUsage Studio;
        public readonly ProcessGroupUsage GradleDaemons;
        public readonly ProcessGroupUsage KotlinDaemons;
        public readonly ProcessGroupUsage Workers;
        public readonly ProcessGroupUsage WslVm;

        public ProcessUsageReport(ProcessGroupUsage studio, ProcessGroupUsage gradleDaemons, ProcessGroupUsage kotlinDaemons, ProcessGroupUsage workers, ProcessGroupUsage wslVm)
        {
            Studio = studio;
            GradleDaemons = gradleDaemons;
            KotlinDaemons = kotlinDaemons;
            Workers = workers;
            WslVm = wslVm;
        }
    }
}
