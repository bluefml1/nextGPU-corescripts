using System.Windows.Controls;

namespace NextGPU.App.Pages;

public partial class DiskManagementPage : Page
{
    public DiskManagementPage()
    {
        InitializeComponent();
        Loaded += (_, _) => BuildButtons();
    }

    private void BuildButtons()
    {
        ChkPanel.Children.Clear();
        PartitionPanel.Children.Clear();

        ActionPageTools.AddPowerShellButton(ChkPanel, "Run CHKDSK Repair (Choose Disk/All)",
            @"scripts\maintenance\Run-ChkDsk-Repair.ps1", "", keepConsoleOpen: true,
            tooltip: "GUI prompt chooses one disk or all fixed disks, runs chkdsk /f, asks restart.");

        ActionPageTools.AddPowerShellButton(PartitionPanel, "Shrink Volume (Extend Existing or Create New)",
            @"scripts\maintenance\Create-Z-Partition.ps1", "", keepConsoleOpen: true,
            tooltip: "Shrink any fixed drive; extend an existing volume (e.g. Z:) or create a new partition with a new letter. Always re-applies rental ACL (Users RX on whole tree including Steam/Playnite).");

        ActionPageTools.AddPowerShellButton(PartitionPanel, "Re-apply Rental ACL (Users RX on whole drive)",
            @"scripts\maintenance\Create-Z-Partition.ps1", "-RentalAclOnly", keepConsoleOpen: true,
            tooltip: "No shrink. Pick a data drive (e.g. Z:), set Users RX + NextGPURestricted deny-delete on root, then /reset /T all folders so Steam/Playnite match Garena. Picking C: uses the safe system-drive lock instead.");

        ActionPageTools.AddPowerShellButton(PartitionPanel, "Lock C: for rental (no Z: needed)",
            @"scripts\maintenance\Create-Z-Partition.ps1", "-RentalAclSystemDrive", keepConsoleOpen: true,
            tooltip: "For machines that do not have Z:. Denies delete for nextGPU on C: without resetting Windows ACLs. The nextGPU profile stays writable. Sign out and back in after it finishes.");
    }
}
