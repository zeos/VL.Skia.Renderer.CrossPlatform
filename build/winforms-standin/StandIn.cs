// A stand-in for System.Windows.Forms in macOS and Linux exports. Temporary: remove it once VL.Skia is fixed. The same as in VL.WebRenderer.
//
// VL compiles one helper struct per .vl document for its adaptive generics. In VL.Skia.vl the Windows-only node
// "RenderWindow (Upcoming Experimental)" uses Form.FormClosing, so VL.Skia's struct implements
// IAdaptiveCreateDefault<FormClosingEventArgs>. Every VL.Skia operation that uses the struct (Arrow, Camera2D,
// Typeface (FromName), ImageReader, ...) then loads System.Windows.Forms, which macOS and Linux do not have: the node
// throws FileNotFoundException. With this assembly the struct loads. Nothing here is ever called: these nodes never
// create a FormClosingEventArgs, only the Windows-only window does.
namespace System.Windows.Forms;

public enum CloseReason
{
    None,
    WindowsShutDown,
    MdiFormClosing,
    UserClosing,
    TaskManagerClosing,
    FormOwnerClosing,
    ApplicationExitCall,
}

public class FormClosingEventArgs : System.ComponentModel.CancelEventArgs
{
    public FormClosingEventArgs(CloseReason closeReason, bool cancel) : base(cancel) => CloseReason = closeReason;

    public CloseReason CloseReason { get; }
}
