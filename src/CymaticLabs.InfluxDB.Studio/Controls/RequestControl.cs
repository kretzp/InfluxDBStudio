using System.Threading.Tasks;
using System.Windows.Forms;
using CymaticLabs.InfluxDB.Data;

namespace CymaticLabs.InfluxDB.Studio.Controls
{
    /// <summary>
    /// Base class for controls that contain and carry out an InfluxDB API request.
    /// </summary>
    public partial class RequestControl : UserControl
    {
        #region Fields

        /// <summary>
        /// Text check mark used in UI.
        /// </summary>
        public const string CheckMark = "✓";

        #endregion Fields

        #region Properties

        /// <summary>
        /// Gets or sets the <see cref="InfluxDB.InfluxDbClient">InfluxDB connection</see> associated
        /// with the request.
        /// </summary>
        private InfluxDbClient influxDbClient;
        private IInfluxSession session;
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public InfluxDbClient InfluxDbClient
        {
            get { return influxDbClient; }
            set { influxDbClient = value; session = value as IInfluxSession; UpdateUIState(); NotifyAvailabilityChanged(); }
        }

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public IInfluxSession Session
        {
            get { return session; }
            set { session = value; influxDbClient = value as InfluxDbClient; UpdateUIState(); NotifyAvailabilityChanged(); }
        }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool IsExecuting { get; protected set; }
        public event System.EventHandler AvailabilityChanged;
        protected void NotifyAvailabilityChanged() { var handler = AvailabilityChanged; if (handler != null) handler(this, System.EventArgs.Empty); }
        public void RequireCapability(InfluxCapability capability)
        {
            if (!Supports(capability)) throw new CapabilityNotSupportedException(capability);
        }
        public virtual InfluxCapability RequiredCapability { get { return InfluxCapability.Unknown; } }

        protected bool Supports(InfluxCapability capability)
        {
            return Session != null && Session.Capabilities.Supports(capability);
        }

        protected virtual void UpdateUIState() { }

        /// <summary>
        /// Gets or sets the name of the database associated with the request.
        /// </summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public string Database { get; set; }

        #endregion Properties

        #region Constructors

        public RequestControl()
        {
            InitializeComponent();
        }

        #endregion Constructors

        #region Methods

        /// <summary>
        /// When overriden in derived classes, executes an InfluxDB API request and processes the result.
        /// </summary>
        public virtual async Task ExecuteRequestAsync() { }

        #endregion Methods
    }
}
