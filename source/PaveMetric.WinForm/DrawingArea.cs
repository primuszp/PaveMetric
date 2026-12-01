using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using System.Drawing.Drawing2D;
using System.Collections.Generic;

namespace PaveMetric
{
    public partial class DrawingArea : UserControl
    {
        private Graphics controlDC;

        double x0 = 0.0;
        double y0 = 0.0;
        double zoom = 1.0;
        double x_Mouse = 0.0;
        double y_Mouse = 0.0;
        double x_MouseDown = 0.0;
        double y_MouseDown = 0.0;
        double x0_MouseDown = 0.0;
        double y0_MouseDown = 0.0;

        public Pos AreaPos0 = new Pos();
        public Pos AreaPos1 = new Pos();
        public Color AreaColor = Color.FromArgb(64, 255, 128, 128);
        public SurfaceError ActualError = null;
        public PavementPhoto PavementPhoto { get; set; }

        private Image photo = null;
        private Line measure_ruler = null;
        private MouseButtons mouseButton = MouseButtons.None;
        private int activeErrorHandle = -1;
        internal event Action BoundaryEditStarting;
        internal event Action TiltCancelled;
        private readonly List<Pos> outlineVertices = new();
        internal event Action<SurfaceError> OutlineCompleted;
        internal event Action<string> OutlineProblem;
        internal int OutlineVertexCount => outlineVertices.Count;
        private Line pendingEdge;
        internal bool HasPendingEdge => pendingEdge != null;
        private bool tiltChanged;
        private int activeBoundaryLine = -1;
        private double boundaryLastMouseY;
        private Pos boundaryPivot;
        private double boundaryAngle;
        private List<Pos> activeCurveEditPoints;
        private List<Pos> activeCompanionCurvePoints;
        private int activeCurveHandle = -1;
        private int activeCurveInsertSegment = -1;
        private Pos activeCurveInsertMidpoint;
        private List<Pos> hoverCurveEditPoints;
        private int hoverCurveHandle = -1;
        private bool hoverCurveMidpoint;
        private SurfaceError errorBeforeEdit;
        private Pos errorMoveOrigin;
        private List<Pos> curvePointsBeforeEdit;
        private List<Pos> companionCurvePointsBeforeEdit;

        public static double Snap(double value, double step, double origin = 0.0)
            => step <= 1e-9 ? value : Math.Round((value - origin) / step) * step + origin;

        private static double SubdivideCell(double cellSize, double targetStep = 0.05)
        {
            if (cellSize <= 1e-9) return targetStep;
            int n = Math.Max(1, (int)Math.Round(cellSize / targetStep));
            return cellSize / n;
        }

        public double SnapX(double errorX)
        {
            var pc = PavementPhoto?.PerspectiveCorrection;
            if (pc == null || pc.ColCount <= 0) return Snap(errorX, 0.05);
            double step = SubdivideCell(pc.PavementWidth / pc.ColCount);
            return Snap(errorX, step, -pc.PavementWidth / 2.0);
        }

        public double SnapY(double errorY)
        {
            var pc = PavementPhoto?.PerspectiveCorrection;
            if (pc == null || pc.RowCount <= 0) return Snap(errorY, 0.05);
            double step = SubdivideCell(pc.Length / pc.RowCount);
            return Snap(errorY, step, PavementPhoto.Section);
        }
        private bool topViewEnabled;
        private bool fastPaint;
        private readonly Timer fastPaintTimer;

        private int ErrorHandleSize => Math.Max(9, (int)Math.Round(9 * DeviceDpi / 96.0));
        private int CurveHandleRadius => Math.Max(4, (int)Math.Round(4 * DeviceDpi / 96.0));
        private int CurveHitRadius => Math.Max(8, (int)Math.Round(8 * DeviceDpi / 96.0));

        public List<Line> Lines = new List<Line>();
        public List<Pos> LeftEdgeCurvePoints = new List<Pos>();
        public List<Pos> RightEdgeCurvePoints = new List<Pos>();
        public List<ErrorLayerControl> ErrorLayers = new List<ErrorLayerControl>();

        int command = 0;
        int subCommand = 0;

        internal event Action<PavementPhoto, FitPoint> FitPointAdded;
        internal BoundaryProbe Probe { get; private set; }
        public event EventHandler InspectionChanged;

        internal void StartProbe(RoadBoundary side)
        {
            if (TopViewEnabled || Photo == null || PavementPhoto?.PerspectiveCorrection.Normalized != true) return;
            CancelActiveEdit();
            Command = 12;
            Cursor = Cursors.Cross;
            Probe = new BoundaryProbe(PavementPhoto, side);
            InspectionChanged?.Invoke(this, EventArgs.Empty);
            Invalidate();
        }

        public int Command
        {
            get { return command; }
            set
            {
                bool modeChanged = value != command || Probe != null;
                Probe = null;
                pendingEdge = null;
                outlineVertices.Clear();
                command = value;
                Cursor = value == 11 ? Cursors.Cross : Cursors.Default;
                subCommand = 0;
                measure_ruler = null;
                Invalidate();
                if (command != 0)
                    ClearErrorSelection();
                if (modeChanged) InspectionChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        public bool RenderNeeded
        {
            get => false;
            set
            {
                if (value)
                    Invalidate();
            }
        }

        public Image Photo
        {
            get { return photo; }
            set
            {
                photo = value;
                Render();
            }
        }

        public Action<Pos, Pos> MeasureAction { get; set; }

        public delegate void MouseMoveEventHandler(object sender, MouseMoveEventArgs e);
        public event MouseMoveEventHandler OnDrawingAreaMouseMove;

        public delegate void CommandEventHAndler(object sender, CommandEventArgs e);
        public event CommandEventHAndler OnCommandStateChanged;
        public event EventHandler<ErrorEditEventArgs> ErrorEditCompleted;
        public event EventHandler<CurveEditEventArgs> CurveEditCompleted;

        public SurfaceError SelectedError { get; private set; }
        public bool TopViewEnabled
        {
            get => topViewEnabled;
            set
            {
                topViewEnabled = value;
                ClearErrorSelection();
                Invalidate();
            }
        }

        public DrawingArea()
        {
            InitializeComponent();
            SetStyle(ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint, true);
            fastPaintTimer = new Timer { Interval = 200 };
            fastPaintTimer.Tick += (sender, e) =>
            {
                fastPaintTimer.Stop();
                fastPaint = false;
                Invalidate();
            };
            Resize += new EventHandler(DrawingArea_Resize);
            MouseDown += new MouseEventHandler(DrawingArea_MouseDown);
            MouseUp += new MouseEventHandler(DrawingArea_MouseUp);
            MouseWheel += new MouseEventHandler(DrawingArea_MouseWheel);
            MouseMove += new MouseEventHandler(DrawingArea_MouseMove);
            Load += new EventHandler(DrawingArea_Load);
            Disposed += new EventHandler(DrawingArea_Disposed);
        }

        void DrawingArea_Load(object sender, EventArgs e)
        {
            if (Lines.Count < 4) ClearLines();
            Invalidate();
        }

        public void ClearLines()
        {
            Lines.Clear();
            for (int i = 0; i < 4; i++)
                Lines.Add(new Line());

            Lines[0].LineColor = Color.LightGreen;
            Lines[0].LineWidth = 2;
            Lines[1].LineColor = Color.LightGreen;
            Lines[1].LineWidth = 2;
            Lines[2].LineColor = Color.Pink;
            Lines[2].LineWidth = 2;
            Lines[3].LineColor = Color.Pink;
            Lines[3].LineWidth = 2;
        }

        public void ResetView()
        {
            x0 = 0.0;
            y0 = 0.0;
            zoom = 1.0;
            Invalidate();
        }

        public void FitImageToView()
        {
            if (photo == null || Width <= 0 || Height <= 0)
            {
                ResetView();
                return;
            }

            zoom = Math.Min((double)Width / photo.Width, (double)Height / photo.Height);
            if (zoom <= 0.0 || double.IsNaN(zoom) || double.IsInfinity(zoom))
                zoom = 1.0;

            x0 = -(Width / zoom - photo.Width) / 2.0;
            y0 = -(Height / zoom - photo.Height) / 2.0;
            Invalidate();
        }

        public Pos ViewToRealPosition(Pos viewPosition)
        {
            if (!topViewEnabled)
                return PavementPhoto?.PerspectiveCorrection.GetRealPosition(viewPosition) ?? new Pos();

            if (PavementPhoto == null || photo == null)
                return new Pos();

            PerspectiveCorrection correction = PavementPhoto.PerspectiveCorrection;
            double w = Math.Max(1, photo.Width - 1);
            double h = Math.Max(1, photo.Height - 1);
            return new Pos(
                correction.PavementWidth * viewPosition.X / w,
                correction.TopViewFarRealY
                    - (correction.TopViewFarRealY - correction.TopViewNearRealY) * viewPosition.Y / h);
        }

        public Pos RealToViewPosition(Pos realPosition)
        {
            if (!topViewEnabled)
                return PavementPhoto?.PerspectiveCorrection.GetScreenPosition(realPosition) ?? new Pos();

            if (PavementPhoto == null || photo == null)
                return new Pos();

            PerspectiveCorrection correction = PavementPhoto.PerspectiveCorrection;
            double w = Math.Max(1, photo.Width - 1);
            double h = Math.Max(1, photo.Height - 1);
            return new Pos(
                w * realPosition.X / correction.PavementWidth,
                h * (correction.TopViewFarRealY - realPosition.Y)
                    / (correction.TopViewFarRealY - correction.TopViewNearRealY));
        }

        void DrawingArea_MouseUp(object sender, MouseEventArgs e)
        {
            if (mouseButton == MouseButtons.Left && activeErrorHandle >= 0 && SelectedError != null)
            {
                ErrorEditCompleted?.Invoke(this, new ErrorEditEventArgs(
                    SelectedError,
                    errorBeforeEdit,
                    SelectedError.Clone()));
            }
            else if (mouseButton == MouseButtons.Left && command == 10 && subCommand == 1)
            {
                AreaPos1.X = x0 + e.X / zoom;
                AreaPos1.Y = y0 + e.Y / zoom;
                subCommand = 0;
                bool click = Math.Max(Math.Abs(AreaPos0.X - AreaPos1.X), Math.Abs(AreaPos0.Y - AreaPos1.Y)) * zoom < 3;
                if (ActualError?.Anchor == DefectAnchor.Photo && (click || outlineVertices.Count > 0))
                    AddOutlineVertex(AreaPos1);
                else
                    RaiseCommandStateChanged(10, 1, AreaPos1.X, AreaPos1.Y);
            }
            else if (mouseButton == MouseButtons.Left
                && activeCurveInsertSegment >= 0
                && activeCurveEditPoints != null)
            {
                activeCurveEditPoints.Insert(activeCurveInsertSegment + 1, new Pos(x0 + e.X / zoom, y0 + e.Y / zoom));
                if (activeCompanionCurvePoints != null && activeCompanionCurvePoints.Count > activeCurveInsertSegment + 1)
                {
                    Pos first = activeCompanionCurvePoints[activeCurveInsertSegment];
                    Pos second = activeCompanionCurvePoints[activeCurveInsertSegment + 1];
                    activeCompanionCurvePoints.Insert(activeCurveInsertSegment + 1,
                        new Pos((first.X + second.X) / 2.0, (first.Y + second.Y) / 2.0));
                }
                RaiseCurveEditCompleted();
                RenderNeeded = true;
            }
            else if (mouseButton == MouseButtons.Left && activeCurveHandle >= 0 && activeCurveEditPoints != null)
            {
                RaiseCurveEditCompleted();
            }
            else if (mouseButton == MouseButtons.Left && activeBoundaryLine >= 0)
            {
                if (tiltChanged) RaiseCommandStateChanged(6, activeBoundaryLine, 0, 0);
            }

            ClearActiveCurveEdit();
            activeErrorHandle = -1;
            activeBoundaryLine = -1;
            errorBeforeEdit = null;
            mouseButton = MouseButtons.None;
        }

        private void RaiseCurveEditCompleted()
        {
            if (curvePointsBeforeEdit == null || activeCurveEditPoints == null)
                return;

            if (!CurvePointsEqual(curvePointsBeforeEdit, activeCurveEditPoints))
                CurveEditCompleted?.Invoke(this, new CurveEditEventArgs(
                    activeCurveEditPoints,
                    curvePointsBeforeEdit,
                    SnapshotPoints(activeCurveEditPoints),
                    activeCompanionCurvePoints,
                    companionCurvePointsBeforeEdit,
                    activeCompanionCurvePoints == null ? null : SnapshotPoints(activeCompanionCurvePoints)));
        }

        private void ClearActiveCurveEdit()
        {
            activeCurveHandle = -1;
            activeCurveInsertSegment = -1;
            activeCurveInsertMidpoint = null;
            activeCurveEditPoints = null;
            activeCompanionCurvePoints = null;
            curvePointsBeforeEdit = null;
            companionCurvePointsBeforeEdit = null;
        }

        /// <summary>
        /// Cancels the drag in progress (curve handle, curve insert, or error handle) and
        /// restores the pre-drag state. Bound to Escape in the main form.
        /// </summary>
        public void CancelActiveEdit()
        {
            bool cancelTilt = activeBoundaryLine >= 0 && tiltChanged;
            activeBoundaryLine = -1;
            tiltChanged = false;
            pendingEdge = null;
            bool changed = false;
            if (activeCurveEditPoints != null && curvePointsBeforeEdit != null)
            {
                activeCurveEditPoints.Clear();
                activeCurveEditPoints.AddRange(curvePointsBeforeEdit);
                changed = true;
            }
            if (activeCompanionCurvePoints != null && companionCurvePointsBeforeEdit != null)
            {
                activeCompanionCurvePoints.Clear();
                activeCompanionCurvePoints.AddRange(companionCurvePointsBeforeEdit);
                changed = true;
            }

            if (activeErrorHandle >= 0 && SelectedError != null && errorBeforeEdit != null)
            {
                SelectedError.CopyBoundsFrom(errorBeforeEdit);
                changed = true;
            }

            ClearActiveCurveEdit();
            activeErrorHandle = -1;
            errorBeforeEdit = null;
            mouseButton = MouseButtons.None;
            if (cancelTilt) TiltCancelled?.Invoke();
            if (changed || cancelTilt) Invalidate();
        }

        private static List<Pos> SnapshotPoints(List<Pos> points)
        {
            List<Pos> result = new List<Pos>(points.Count);
            foreach (Pos point in points)
                result.Add(new Pos(point.X, point.Y));
            return result;
        }

        private static bool CurvePointsEqual(List<Pos> first, List<Pos> second)
        {
            if (first.Count != second.Count)
                return false;

            for (int i = 0; i < first.Count; i++)
            {
                if (Math.Abs(first[i].X - second[i].X) > 1e-9 || Math.Abs(first[i].Y - second[i].Y) > 1e-9)
                    return false;
            }

            return true;
        }

        void DrawingArea_MouseMove(object sender, MouseEventArgs e)
        {
            if (outlineVertices.Count > 0) Invalidate();
            switch (mouseButton)
            {
                case MouseButtons.None:
                    x_Mouse = x0 + e.X / zoom;
                    y_Mouse = y0 + e.Y / zoom;

                    if (OnDrawingAreaMouseMove != null)
                    {
                        OnDrawingAreaMouseMove(this, new MouseMoveEventArgs(x_Mouse, y_Mouse));
                    }

                    if (command == 0)
                    {
                        int hoveredHandle = HitTestSelectedHandle(e.Location);
                        int curveHandle = HitTestCurveHandle(e.Location, out List<Pos> hoveredPoints, out bool hoverMidpoint);
                        if (!ReferenceEquals(hoveredPoints, hoverCurveEditPoints)
                            || curveHandle != hoverCurveHandle
                            || hoverMidpoint != hoverCurveMidpoint)
                        {
                            hoverCurveEditPoints = hoveredPoints;
                            hoverCurveHandle = curveHandle;
                            hoverCurveMidpoint = hoverMidpoint;
                            Invalidate();
                        }

                        bool insideError = hoveredHandle < 0 && SelectedError != null
                            && IsInsideSelectedError(x_Mouse, y_Mouse);
                        Cursor = curveHandle >= 0
                            ? Cursors.SizeAll
                            : hoveredHandle == 0 || hoveredHandle == 2
                                ? Cursors.SizeNWSE
                                : hoveredHandle == 1 || hoveredHandle == 3
                                    ? Cursors.SizeNESW
                                    : insideError
                                        ? Cursors.SizeAll
                                        : Cursors.Default;
                    }
                    else if (hoverCurveEditPoints != null || hoverCurveHandle >= 0)
                    {
                        hoverCurveEditPoints = null;
                        hoverCurveHandle = -1;
                        hoverCurveMidpoint = false;
                        Invalidate();
                    }

                    switch (command)
                    {
                        case 3:
                        case 4:
                            if (pendingEdge != null)
                            {
                                pendingEdge.P1 = new Pos(x_Mouse, y_Mouse);
                                RenderNeeded = true;
                            }
                            break;
                        case 5:
                            if (subCommand == 1)
                            {
                                measure_ruler.P1.X = x_Mouse;
                                measure_ruler.P1.Y = y_Mouse;
                                RenderNeeded = true;
                            }
                            break;
                        case 10:
                            if (subCommand == 1)
                            {
                                AreaPos1.X = x_Mouse;
                                AreaPos1.Y = y_Mouse;
                                RenderNeeded = true;
                            }
                            break;
                    }
                    break;
                case MouseButtons.Right:
                    double dx = e.X - x_MouseDown;
                    double dy = e.Y - y_MouseDown;
                    x0 = x0_MouseDown - dx / zoom;
                    y0 = y0_MouseDown - dy / zoom;
                    BeginFastPaint();
                    RenderNeeded = true;
                    break;
                case MouseButtons.Left:
                    if (activeBoundaryLine >= 0)
                    {
                        double mouseY = y0 + e.Y / zoom;
                        double deltaY = mouseY - boundaryLastMouseY;
                        boundaryAngle += deltaY / 300.0;
                        boundaryLastMouseY = mouseY;
                        if (deltaY != 0) tiltChanged |= RotateBoundaryAroundPivot(activeBoundaryLine);
                        RenderNeeded = true;
                    }
                    else if (activeErrorHandle >= 0 && SelectedError != null)
                    {
                        if (activeErrorHandle == 4)
                            MoveSelectedError(x0 + e.X / zoom, y0 + e.Y / zoom);
                        else
                            UpdateSelectedErrorFromHandle(activeErrorHandle, x0 + e.X / zoom, y0 + e.Y / zoom);
                        RenderNeeded = true;
                    }
                    else if (activeCurveHandle >= 0 && activeCurveEditPoints != null)
                    {
                        double previousX = activeCurveEditPoints[activeCurveHandle].X;
                        double previousY = activeCurveEditPoints[activeCurveHandle].Y;
                        activeCurveEditPoints[activeCurveHandle].X = x0 + e.X / zoom;
                        if (activeCurveHandle == 0)
                        {
                            bool isLeft = ReferenceEquals(activeCurveEditPoints, LeftEdgeCurvePoints);
                            activeCurveEditPoints[activeCurveHandle].Y = isLeft ? Lines[1].P0.Y : Lines[1].P1.Y;
                        }
                        else if (activeCurveHandle == activeCurveEditPoints.Count - 1)
                        {
                            bool isLeft = ReferenceEquals(activeCurveEditPoints, LeftEdgeCurvePoints);
                            activeCurveEditPoints[activeCurveHandle].Y = isLeft ? Lines[0].P0.Y : Lines[0].P1.Y;
                        }
                        else
                            activeCurveEditPoints[activeCurveHandle].Y = y0 + e.Y / zoom;

                        if (activeCompanionCurvePoints != null
                            && activeCompanionCurvePoints.Count == activeCurveEditPoints.Count)
                        {
                            Pos companion = activeCompanionCurvePoints[activeCurveHandle];
                            companion.X += activeCurveEditPoints[activeCurveHandle].X - previousX;
                            companion.Y += activeCurveEditPoints[activeCurveHandle].Y - previousY;
                        }
                        RenderNeeded = true;
                    }
                    else if (activeCurveInsertSegment >= 0 && activeCurveEditPoints != null)
                    {
                        x_Mouse = x0 + e.X / zoom;
                        y_Mouse = y0 + e.Y / zoom;
                        RenderNeeded = true;
                    }
                    else if (command == 10 && subCommand == 1)
                    {
                        AreaPos1.X = x0 + e.X / zoom;
                        AreaPos1.Y = y0 + e.Y / zoom;
                        RenderNeeded = true;
                    }
                    break;
            }
        }

        void DrawingArea_MouseWheel(object sender, MouseEventArgs e)
        {
            double anchorX = x0 + e.X / zoom, anchorY = y0 + e.Y / zoom;
            if (e.Delta > 0)
            {
                zoom *= 1.333;
            }
            else
            {
                zoom /= 1.333;
            }

            if (zoom > 16.0) zoom = 16.0;
            if (zoom < 0.05) zoom = 0.05;

            x0 = anchorX - e.X / zoom;
            y0 = anchorY - e.Y / zoom;

            BeginFastPaint();
            RenderNeeded = true;
        }

        /// <summary>
        /// Switches to fast (low-quality) image interpolation during pan/zoom; a short timer
        /// repaints in high quality once the interaction pauses.
        /// </summary>
        private void BeginFastPaint()
        {
            fastPaint = true;
            fastPaintTimer.Stop();
            fastPaintTimer.Start();
        }

        void DrawingArea_MouseDown(object sender, MouseEventArgs e)
        {
            mouseButton = e.Button;
            int prevCommand = command;
            int prevSubCommand = subCommand;

            switch (mouseButton)
            {
                case MouseButtons.Left:
                    x_Mouse = x0 + e.X / zoom;
                    y_Mouse = y0 + e.Y / zoom;

                    if (Probe != null)
                    {
                        if (photo != null && x_Mouse >= 0 && y_Mouse >= 0 && x_Mouse < photo.Width && y_Mouse < photo.Height)
                        {
                            int before = Probe.Count;
                            Probe.Measure(new Pos(x_Mouse, y_Mouse));
                            if (Probe.Count > before)
                            {
                                var point = new FitPoint { Side = Probe.Side, Pixel = Probe.Sample, OriginalDistance = Probe.Distance };
                                PavementPhoto.FitPoints.Add(point);
                                FitPointAdded?.Invoke(PavementPhoto, point);
                            }
                            InspectionChanged?.Invoke(this, EventArgs.Empty);
                            Invalidate();
                        }
                        return;
                    }

                    if (command == 0 && PavementPhoto != null)
                    {
                        if (e.Clicks >= 2)
                        {
                            int resetLine = HitTestBoundaryTiltHandle(e.Location);
                            if (resetLine >= 0)
                            {
                                BoundaryEditStarting?.Invoke();
                                if (ResetBoundaryToHorizontal(resetLine)) RaiseCommandStateChanged(6, resetLine, 0, 0);
                                RenderNeeded = true;
                                break;
                            }
                        }

                        activeBoundaryLine = HitTestBoundaryTiltHandle(e.Location);
                        if (activeBoundaryLine >= 0)
                        {
                            BoundaryEditStarting?.Invoke();
                            tiltChanged = false;
                            boundaryLastMouseY = y_Mouse;
                            Line boundary = GetDisplayLine(activeBoundaryLine);
                            boundaryPivot = GetBoundaryPivot(activeBoundaryLine);
                            boundaryAngle = Math.Atan2(boundary.P1.Y - boundary.P0.Y, boundary.P1.X - boundary.P0.X);
                            break;
                        }

                        activeCurveHandle = HitTestCurveHandle(e.Location, out activeCurveEditPoints, out bool midpoint);
                        if (activeCurveHandle >= 0)
                        {
                            BoundaryEditStarting?.Invoke();
                            curvePointsBeforeEdit = SnapshotPoints(activeCurveEditPoints);
                            activeCompanionCurvePoints = ReferenceEquals(activeCurveEditPoints, LeftEdgeCurvePoints)
                                ? RightEdgeCurvePoints
                                : LeftEdgeCurvePoints;
                            if (activeCompanionCurvePoints.Count != activeCurveEditPoints.Count)
                                activeCompanionCurvePoints = null;
                            // Endpoints define pavement width independently — no companion drag.
                            if (activeCurveHandle == 0 || activeCurveHandle == activeCurveEditPoints.Count - 1)
                                activeCompanionCurvePoints = null;
                            companionCurvePointsBeforeEdit = activeCompanionCurvePoints == null
                                ? null
                                : SnapshotPoints(activeCompanionCurvePoints);
                            if (midpoint)
                            {
                                activeCurveInsertSegment = activeCurveHandle;
                                PointF midpointPoint = GetCurveSegmentMidpoint(
                                    activeCurveEditPoints,
                                    activeCurveInsertSegment,
                                    ToControlPoint(activeCurveEditPoints[activeCurveInsertSegment]),
                                    ToControlPoint(activeCurveEditPoints[activeCurveInsertSegment + 1]));
                                activeCurveInsertMidpoint = new Pos(x0 + midpointPoint.X / zoom, y0 + midpointPoint.Y / zoom);
                                activeCurveHandle = -1;
                            }

                            break;
                        }

                        activeErrorHandle = HitTestSelectedHandle(e.Location);
                        if (activeErrorHandle >= 0 && SelectedError != null)
                        {
                            errorBeforeEdit = SelectedError.Clone();
                            break;
                        }

                        if (SelectedError != null && IsInsideSelectedError(x_Mouse, y_Mouse))
                        {
                            activeErrorHandle = 4;
                            errorBeforeEdit = SelectedError.Clone();
                            Pos real = ViewToRealPosition(new Pos(x_Mouse, y_Mouse));
                            double pw2 = PavementPhoto.PerspectiveCorrection.PavementWidth / 2.0;
                            errorMoveOrigin = new Pos(real.X - pw2, real.Y + PavementPhoto.Section);
                            break;
                        }

                        SelectErrorAt(x_Mouse, y_Mouse);
                        break;
                    }

                    switch (command)
                    {
                        case 1:
                            if (photo == null) break;
                            BoundaryEditStarting?.Invoke();
                            Lines[0].P0.X = 0.0;
                            Lines[0].P1.X = photo.Width;
                            Lines[0].P0.Y = y_Mouse;
                            Lines[0].P1.Y = y_Mouse;
                            command = 0;
                            RenderNeeded = true;
                            RaiseCommandStateChanged(1, 1, x_Mouse, y_Mouse);
                            break;
                        case 2:
                            if (photo == null) break;
                            BoundaryEditStarting?.Invoke();
                            Lines[1].P0.X = 0.0;
                            Lines[1].P1.X = photo.Width;
                            Lines[1].P0.Y = y_Mouse;
                            Lines[1].P1.Y = y_Mouse;
                            command = 0;
                            RenderNeeded = true;
                            RaiseCommandStateChanged(2, 1, x_Mouse, y_Mouse);
                            break;
                        case 3:
                        case 4:
                            if (photo == null) break;
                            if (pendingEdge == null)
                            {
                                pendingEdge = new Line { P0 = new Pos(x_Mouse, y_Mouse), P1 = new Pos(x_Mouse, y_Mouse),
                                    LineWidth = 2, LineColor = Color.Pink };
                                subCommand = 1;
                                InspectionChanged?.Invoke(this, EventArgs.Empty);
                            }
                            else
                            {
                                var end = new Pos(x_Mouse, y_Mouse);
                                if (Math.Abs(pendingEdge.P0.Y - end.Y) < 1e-6) break;
                                BoundaryEditStarting?.Invoke();
                                pendingEdge.P1 = end;
                                Lines[command - 1] = pendingEdge;
                                pendingEdge = null;
                                command = 0;
                                subCommand = 0;
                                RaiseCommandStateChanged(prevCommand, 1, x_Mouse, y_Mouse);
                            }
                            RenderNeeded = true;
                            break;
                        case 5:
                            if (subCommand == 0)
                            {
                                measure_ruler = new Line();
                                measure_ruler.P0.X = x_Mouse;
                                measure_ruler.P0.Y = y_Mouse;
                                measure_ruler.P1.X = x_Mouse;
                                measure_ruler.P1.Y = y_Mouse;
                                subCommand = 1;
                            }
                            else
                            {
                                command = 0;
                                subCommand = 0;
                                measure_ruler.P1 = new Pos(x_Mouse, y_Mouse);
                                CalcMeasureLength();
                                InspectionChanged?.Invoke(this, EventArgs.Empty);
                            }
                            RenderNeeded = true;
                            break;
                        case 10:
                            if (outlineVertices.Count > 0 && e.Clicks >= 2)
                            {
                                FinishOutline();
                                return;
                            }
                            if (PavementPhoto?.PerspectiveCorrection.Normalized != true || ActualError == null)
                                break;
                            subCommand = 1;
                            AreaPos0.X = x_Mouse;
                            AreaPos0.Y = y_Mouse;
                            AreaPos1.X = x_Mouse;
                            AreaPos1.Y = y_Mouse;
                            break;
                    }

                    if ((prevCommand < 1 || prevCommand > 4) && OnCommandStateChanged != null)
                    {
                        CommandEventArgs eventArgs = new CommandEventArgs();
                        eventArgs.Command = prevCommand;
                        eventArgs.SubCommand = prevSubCommand;
                        eventArgs.MouseX = x_Mouse;
                        eventArgs.MouseY = y_Mouse;
                        OnCommandStateChanged(this, eventArgs);
                    }
                    break;
                case MouseButtons.Right:
                    if (command == 0 && PavementPhoto != null)
                    {
                        int handle = HitTestCurveHandle(e.Location, out List<Pos> points, out bool midpoint);
                        if (handle > 0 && !midpoint && points != null && handle < points.Count - 1)
                        {
                            BoundaryEditStarting?.Invoke();
                            List<Pos> before = SnapshotPoints(points);
                            List<Pos> companion = ReferenceEquals(points, LeftEdgeCurvePoints)
                                ? RightEdgeCurvePoints
                                : LeftEdgeCurvePoints;
                            List<Pos> companionBefore = companion.Count == points.Count ? SnapshotPoints(companion) : null;
                            points.RemoveAt(handle);
                            if (companionBefore != null)
                                companion.RemoveAt(handle);
                            CurveEditCompleted?.Invoke(this, new CurveEditEventArgs(
                                points, before, SnapshotPoints(points), companion, companionBefore,
                                companionBefore == null ? null : SnapshotPoints(companion)));
                            mouseButton = MouseButtons.None;
                            RenderNeeded = true;
                            break;
                        }
                    }

                    x0_MouseDown = x0;
                    y0_MouseDown = y0;
                    x_MouseDown = e.X;
                    y_MouseDown = e.Y;
                    break;
            }

        }

        private void RaiseCommandStateChanged(int currentCommand, int currentSubCommand, double mouseX, double mouseY)
        {
            OnCommandStateChanged?.Invoke(this, new CommandEventArgs
            {
                Command = currentCommand,
                SubCommand = currentSubCommand,
                MouseX = mouseX,
                MouseY = mouseY
            });
        }

        public void SelectError(SurfaceError error)
        {
            SelectedError = error;
            InspectionChanged?.Invoke(this, EventArgs.Empty);
            Invalidate();
        }

        public void ClearErrorSelection()
        {
            SelectedError = null;
            InspectionChanged?.Invoke(this, EventArgs.Empty);
            activeErrorHandle = -1;
            errorBeforeEdit = null;
            Invalidate();
        }

        private void DrawingArea_Resize(object sender, EventArgs e)
        {
            if (Width > 0 && Height > 0)
                Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            controlDC = e.Graphics;
            if (fastPaint)
            {
                controlDC.SmoothingMode = SmoothingMode.HighSpeed;
                controlDC.InterpolationMode = InterpolationMode.NearestNeighbor;
            }
            else
            {
                controlDC.SmoothingMode = SmoothingMode.AntiAlias;
                controlDC.InterpolationMode = InterpolationMode.HighQualityBilinear;
            }

            try
            {
                RenderFrame();
            }
            finally
            {
                controlDC = null;
            }
        }

        private void Clear()
        {
            controlDC.Clear(Theme.Canvas);
        }

        private void RenderErrors()
        {
            if (PavementPhoto == null) return;
            foreach (SurfaceError error in PavementPhoto.Errors)
            {
                var layer = ErrorLayers.FirstOrDefault(l => l.ErrorCode == error.ErrorCode);
                if (layer?.IsVisible != true) continue;
                Point[] points = ToControlPolygon(GetErrorViewPolygon(error));
                ErrorOverlay.Draw(controlDC, points, error.ErrorCode, layer.LayerColor, DeviceDpi / 96f);
            }
            if (PavementPhoto.PerspectiveCorrection.Normalized)
                foreach (var m in PavementPhoto.Measurements)
                {
                    var path = m.Pixels.Select(p => topViewEnabled ?
                        RealToViewPosition(PavementPhoto.PerspectiveCorrection.GetRealPosition(p)) : p).ToArray();
                    RoadMeasurement.Draw(controlDC, ToControlPolygon(path), m.Stroke, DeviceDpi / 96f);
                }
            if (SelectedError != null && ErrorLayers.Any(l => l.ErrorCode == SelectedError.ErrorCode && l.IsVisible)
                && PavementPhoto.Errors.Contains(SelectedError))
                DrawErrorSelection(ToControlPolygon(GetErrorViewPolygon(SelectedError)), GetErrorScreenPoints(SelectedError));
        }

        private Point[] ToControlPolygon(Pos[] positions)
        {
            return Array.ConvertAll(positions, p => new Point((int)((p.X - x0) * zoom), (int)((p.Y - y0) * zoom)));
        }

        public void Render()
        {
            Invalidate();
        }

        private void RenderFrame()
        {
            Clear();

            if (photo == null) return;
            DrawImage(photo, 0, 0);

            if (Probe != null)
            {
                // The next photograph landmark should be picked without tracing the grid.
                foreach (var point in PavementPhoto.FitPoints)
                {
                    if (point.Side != Probe.Side || point.Pixel == null) continue;
                    PointF saved = ToControlPoint(point.Pixel);
                    controlDC.FillEllipse(Brushes.Black, saved.X - 3, saved.Y - 3, 6, 6);
                    controlDC.FillEllipse(Brushes.White, saved.X - 2, saved.Y - 2, 4, 4);
                }
                if (Probe.Sample != null)
                {
                    PointF a = ToControlPoint(Probe.Sample), b = ToControlPoint(Probe.Closest);
                    float r = 5 * DeviceDpi / 96f;
                    using var dark = new Pen(Color.Black, 4 * DeviceDpi / 96f);
                    using var light = new Pen(Color.White, 2 * DeviceDpi / 96f);
                    foreach (Pen pen in new[] { dark, light })
                    {
                        controlDC.DrawLine(pen, a, b);
                        controlDC.DrawLine(pen, a.X - r, a.Y, a.X + r, a.Y);
                        controlDC.DrawLine(pen, a.X, a.Y - r, a.X, a.Y + r);
                        controlDC.DrawEllipse(pen, b.X - r, b.Y - r, 2 * r, 2 * r);
                    }
                }
                return;
            }

            for (int i = 0; i < Lines.Count; i++)
            {
                if (topViewEnabled)
                {
                    // Top view: Lines holds the border and grid built by the main form —
                    // draw them as-is, without the perspective-view curve substitutions.
                    DrawLine(Lines[i]);
                    continue;
                }

                if (i == 2 && LeftEdgeCurvePoints.Count >= 2)
                    continue;
                if (i == 3 && RightEdgeCurvePoints.Count >= 2)
                    continue;

                DrawLine(GetDisplayLine(i));
            }

            if (pendingEdge != null) DrawLine(pendingEdge);
            if (measure_ruler != null)
            {
                DrawLine(measure_ruler);
            }

            if (!topViewEnabled)
            {
                DrawBoundaryTiltHandle(0);
                DrawBoundaryTiltHandle(1);
                DrawCurvePoints(LeftEdgeCurvePoints, Color.Pink);
                DrawCurvePoints(RightEdgeCurvePoints, Color.Pink);
                DrawCurveRubberLines();
            }

            RenderErrors();
            if (outlineVertices.Count > 0)
            {
                var preview = outlineVertices.Select(ToControlPoint).ToList();
                preview.Add(ToControlPoint(new Pos(x_Mouse, y_Mouse)));
                using var rim = new Pen(Color.Black, 4);
                using var line = new Pen(Color.FromArgb(255, AreaColor), 2);
                controlDC.DrawLines(rim, preview.ToArray());
                controlDC.DrawLines(line, preview.ToArray());
                foreach (var corner in preview.Take(outlineVertices.Count))
                    controlDC.FillRectangle(Brushes.White, corner.X - 2, corner.Y - 2, 4, 4);
            }
            else if (command == 10 && subCommand == 1)
                DrawSelectedArea();

        }

        private void AddOutlineVertex(Pos p)
        {
            if (photo == null || p.X < 0 || p.Y < 0 || p.X >= photo.Width || p.Y >= photo.Height) return;
            if (outlineVertices.Count > 0 && outlineVertices[^1].X == p.X && outlineVertices[^1].Y == p.Y) return;
            outlineVertices.Add(new Pos(p.X, p.Y));
            InspectionChanged?.Invoke(this, EventArgs.Empty);
            Invalidate();
        }

        internal void RemoveOutlineVertex()
        {
            if (outlineVertices.Count == 0) return;
            outlineVertices.RemoveAt(outlineVertices.Count - 1);
            InspectionChanged?.Invoke(this, EventArgs.Empty);
            Invalidate();
        }

        internal void FinishOutline()
        {
            var pc = PavementPhoto?.PerspectiveCorrection;
            if (pc?.Normalized != true || ActualError?.Anchor != DefectAnchor.Photo) return;
            var result = new SurfaceError { ErrorCode = ActualError.ErrorCode };
            var pixels = topViewEnabled
                ? outlineVertices.Select(p => pc.GetScreenPosition(ViewToRealPosition(p))).ToList()
                : outlineVertices;
            if (!result.TrySetPhotoOutline(pixels, pc, PavementPhoto.Section))
            {
                OutlineProblem?.Invoke("A körvonalhoz legalább három mérhető, területet bezáró pont szükséges. Ellenőrizze a kereszteződéseket. Backspace: utolsó pont törlése.");
                return;
            }
            OutlineCompleted?.Invoke(result);
        }

        // Both the preview and mouse-up use snapped road coordinates. Image Y
        // alone does not determine station on a tilted or curved cross-section.
        internal bool TryGetNewErrorBounds(out SurfaceError bounds)
        {
            bounds = null;
            var pc = PavementPhoto?.PerspectiveCorrection;
            if (pc?.Normalized != true || ActualError == null || !pc.HasUsableCoordinates) return false;
            Pos a = ViewToRealPosition(AreaPos0), b = ViewToRealPosition(AreaPos1);
            if (!double.IsFinite(a.X + a.Y + b.X + b.Y)) return false;
            double halfWidth = pc.PavementWidth / 2, section = PavementPhoto.Section;
            double X(double x) => Math.Clamp(SnapX(x - halfWidth), -halfWidth, halfWidth);
            double Y(double y) => Math.Clamp(SnapY(section + y), section, section + pc.Length);
            bounds = new SurfaceError
            {
                Anchor = ActualError.Anchor,
                ErrorCode = ActualError.ErrorCode,
                Left = X(Math.Min(a.X, b.X)), Right = X(Math.Max(a.X, b.X)),
                StartSection = Y(Math.Min(a.Y, b.Y)), EndSection = Y(Math.Max(a.Y, b.Y))
            };
            return bounds.Right - bounds.Left >= .001 && bounds.EndSection - bounds.StartSection >= .001;
        }

        public void DrawSelectedArea()
        {
            if (!TryGetNewErrorBounds(out SurfaceError bounds)) return;
            Pos[] corners = GetErrorViewPolygon(bounds);
            var layer = ErrorLayers.FirstOrDefault(l => l.ErrorCode == ActualError.ErrorCode);
            ErrorOverlay.Draw(controlDC, ToControlPolygon(corners), ActualError.ErrorCode,
                layer?.LayerColor ?? AreaColor, DeviceDpi / 96f);
        }

        private void SelectErrorAt(double screenX, double screenY)
        {
            if (PavementPhoto == null || !PavementPhoto.PerspectiveCorrection.Normalized)
            {
                SelectError(null);
                return;
            }

            for (int i = PavementPhoto.Errors.Count - 1; i >= 0; i--)
            {
                SurfaceError error = PavementPhoto.Errors[i];
                if (IsErrorVisible(error) && ContainsViewPoint(error, new Pos(screenX, screenY)))
                {
                    SelectError(error);
                    return;
                }
            }

            SelectError(null);
        }

        private bool IsErrorVisible(SurfaceError error)
        {
            foreach (ErrorLayerControl layer in ErrorLayers)
            {
                if (layer.ErrorCode == error.ErrorCode)
                    return layer.IsVisible;
            }

            return false;
        }

        private void UpdateSelectedErrorFromHandle(int handle, double screenX, double screenY)
        {
            double pavementWidth2 = PavementPhoto.PerspectiveCorrection.PavementWidth / 2.0;
            Pos real = ViewToRealPosition(new Pos(screenX, screenY));
            double x = SnapX(real.X - pavementWidth2);
            double y = SnapY(real.Y + PavementPhoto.Section);
            if (!double.IsFinite(x) || !double.IsFinite(y)) return;
            // An old footprint may already extend beyond the section. Its handle can
            // move back onto the road without jumping on the first mouse movement.
            x = Math.Clamp(x, Math.Min(-pavementWidth2, errorBeforeEdit.Left), Math.Max(pavementWidth2, errorBeforeEdit.Right));
            y = Math.Clamp(y, Math.Min(PavementPhoto.Section, errorBeforeEdit.StartSection),
                Math.Max(PavementPhoto.Section + PavementPhoto.PerspectiveCorrection.Length, errorBeforeEdit.EndSection));
            const double minimumSize = 0.001;

            if (handle == 0 || handle == 3)
                SelectedError.Left = Math.Min(x, SelectedError.Right - minimumSize);
            else
                SelectedError.Right = Math.Max(x, SelectedError.Left + minimumSize);

            if (handle == 0 || handle == 1)
                SelectedError.StartSection = Math.Min(y, SelectedError.EndSection - minimumSize);
            else
                SelectedError.EndSection = Math.Max(y, SelectedError.StartSection + minimumSize);
            SelectedError.TransformOutlineFrom(errorBeforeEdit, PavementPhoto.PerspectiveCorrection, PavementPhoto.Section);
        }

        private void MoveSelectedError(double screenX, double screenY)
        {
            double pw2 = PavementPhoto.PerspectiveCorrection.PavementWidth / 2.0;
            Pos real = ViewToRealPosition(new Pos(screenX, screenY));
            double currentX = real.X - pw2;
            double currentY = real.Y + PavementPhoto.Section;

            double dx = currentX - errorMoveOrigin.X;
            double dy = currentY - errorMoveOrigin.Y;
            double w = errorBeforeEdit.Right - errorBeforeEdit.Left;
            double h = errorBeforeEdit.EndSection - errorBeforeEdit.StartSection;

            double newLeft = SnapX(errorBeforeEdit.Left + dx);
            double newStart = SnapY(errorBeforeEdit.StartSection + dy);
            if (!double.IsFinite(newLeft) || !double.IsFinite(newStart)) return;
            newLeft = Math.Clamp(newLeft, Math.Min(-pw2, errorBeforeEdit.Left),
                Math.Max(pw2 - w, errorBeforeEdit.Left));
            newStart = Math.Clamp(newStart, Math.Min(PavementPhoto.Section, errorBeforeEdit.StartSection),
                Math.Max(PavementPhoto.Section + PavementPhoto.PerspectiveCorrection.Length - h, errorBeforeEdit.StartSection));
            SelectedError.Left = newLeft;
            SelectedError.Right = newLeft + w;
            SelectedError.StartSection = newStart;
            SelectedError.EndSection = newStart + h;
            SelectedError.TransformOutlineFrom(errorBeforeEdit, PavementPhoto.PerspectiveCorrection, PavementPhoto.Section);
        }

        private bool IsInsideSelectedError(double screenX, double screenY)
        {
            if (SelectedError == null || PavementPhoto == null
                || !PavementPhoto.PerspectiveCorrection.Normalized
                || !IsErrorVisible(SelectedError))
                return false;

            return ContainsViewPoint(SelectedError, new Pos(screenX, screenY));
        }

        private bool ContainsViewPoint(SurfaceError error, Pos point) =>
            SurfaceError.ContainsPoint(GetErrorViewPolygon(error), point);

        private Pos[] GetErrorViewPolygon(SurfaceError error)
        {
            if (topViewEnabled && !error.HasImageOutline) return GetErrorViewCorners(error);
            Pos[] polygon = error.GetImageOutline(PavementPhoto.PerspectiveCorrection, PavementPhoto.Section);
            if (topViewEnabled)
                for (int i = 0; i < polygon.Length; i++)
                    polygon[i] = RealToViewPosition(PavementPhoto.PerspectiveCorrection.GetRealPosition(polygon[i]));
            return polygon;
        }

        private int HitTestSelectedHandle(Point mousePoint)
        {
            if (SelectedError == null)
                return -1;

            Point[] points = GetErrorScreenPoints(SelectedError);
            int radius = ErrorHandleSize;
            for (int i = 0; i < points.Length; i++)
            {
                if (Math.Abs(mousePoint.X - points[i].X) <= radius
                    && Math.Abs(mousePoint.Y - points[i].Y) <= radius)
                    return i;
            }

            return -1;
        }

        private Point[] GetErrorScreenPoints(SurfaceError error) => ToControlPolygon(GetErrorViewCorners(error));

        private Pos[] GetErrorViewCorners(SurfaceError error)
        {
            double pavementWidth2 = PavementPhoto.PerspectiveCorrection.PavementWidth / 2.0;
            double startSection = PavementPhoto.Section;
            Pos[] realCorners =
            {
                new Pos(error.Left + pavementWidth2, error.StartSection - startSection),
                new Pos(error.Right + pavementWidth2, error.StartSection - startSection),
                new Pos(error.Right + pavementWidth2, error.EndSection - startSection),
                new Pos(error.Left + pavementWidth2, error.EndSection - startSection)
            };

            return Array.ConvertAll(realCorners, RealToViewPosition);
        }

        private void DrawErrorSelection(Point[] outlinePoints, Point[] cornerHandles)
        {
            using Pen outline = new Pen(Color.White, 2.0f) { DashStyle = DashStyle.Dash };
            controlDC.DrawPolygon(outline, outlinePoints);

            // Handles only at the four draggable corners — the outline polygon may contain
            // many interpolated points along curved edges.
            int size = ErrorHandleSize;
            int half = size / 2;
            foreach (Point point in cornerHandles)
            {
                Rectangle handle = new Rectangle(point.X - half, point.Y - half, size, size);
                controlDC.FillRectangle(Brushes.White, handle);
                controlDC.DrawRectangle(Pens.Black, handle);
            }
        }

        public void DrawLine(Line line)
        {
            using Pen pen = new Pen(line.LineColor, (float)line.LineWidth);

            float x1 = (float)((line.P0.X - x0) * zoom);
            float y1 = (float)((line.P0.Y - y0) * zoom);
            float x2 = (float)((line.P1.X - x0) * zoom);
            float y2 = (float)((line.P1.Y - y0) * zoom);

            controlDC.DrawLine(pen, x1, y1, x2, y2);
        }

        private Line GetDisplayLine(int index)
        {
            if (index < 2 && Lines[index].P0.X == Lines[index].P1.X && Lines[index].P0.Y == Lines[index].P1.Y)
                return Lines[index];
            if (index == 1 && LeftEdgeCurvePoints.Count >= 2 && RightEdgeCurvePoints.Count >= 2)
                return CreateDisplayLine(LeftEdgeCurvePoints[0], RightEdgeCurvePoints[0], Lines[index]);

            if (index == 0 && LeftEdgeCurvePoints.Count >= 2 && RightEdgeCurvePoints.Count >= 2)
                return CreateDisplayLine(
                    LeftEdgeCurvePoints[LeftEdgeCurvePoints.Count - 1],
                    RightEdgeCurvePoints[RightEdgeCurvePoints.Count - 1],
                    Lines[index]);

            return Lines[index];
        }

        private static Line CreateDisplayLine(Pos p0, Pos p1, Line source)
        {
            return new Line
            {
                P0 = new Pos(p0.X, p0.Y),
                P1 = new Pos(p1.X, p1.Y),
                LineColor = source.LineColor,
                LineWidth = source.LineWidth
            };
        }

        private void DrawCurvePoints(List<Pos> points, Color color)
        {
            if (points.Count == 0)
                return;

            using Pen pen = new Pen(color, 2.0f);
            using SolidBrush brush = new SolidBrush(color);
            using SolidBrush midpointBrush = new SolidBrush(Color.LightGreen);
            if (points.Count > 2)
            {
                List<Pos> smoothPoints = PerspectiveCorrection.GetSmoothEdgePoints(points);
                for (int i = 1; i < smoothPoints.Count; i++)
                    controlDC.DrawLine(pen, ToControlPoint(smoothPoints[i - 1]), ToControlPoint(smoothPoints[i]));
            }

            bool hoveredList = ReferenceEquals(points, hoverCurveEditPoints);
            PointF? previous = null;
            for (int i = 0; i < points.Count; i++)
            {
                Pos point = points[i];
                PointF current = ToControlPoint(point);

                if (previous.HasValue)
                {
                    if (points.Count == 2)
                        controlDC.DrawLine(pen, previous.Value, current);

                    PointF midpoint = GetCurveSegmentMidpoint(points, i - 1, previous.Value, current);
                    bool hovered = hoveredList && hoverCurveMidpoint && hoverCurveHandle == i - 1;
                    DrawHandleDot(midpoint, midpointBrush, hovered);
                }

                DrawHandleDot(current, brush, hoveredList && !hoverCurveMidpoint && hoverCurveHandle == i);
                previous = current;
            }
        }

        private void DrawHandleDot(PointF center, Brush brush, bool hovered)
        {
            int radius = hovered ? CurveHandleRadius + 2 : CurveHandleRadius;
            float x = center.X - radius;
            float y = center.Y - radius;
            float size = radius * 2;
            if (hovered)
            {
                using SolidBrush glow = new SolidBrush(Color.FromArgb(96, 255, 255, 255));
                controlDC.FillEllipse(glow, x - 3, y - 3, size + 6, size + 6);
            }

            controlDC.FillEllipse(hovered ? Brushes.Orange : brush, x, y, size, size);
            controlDC.DrawEllipse(Pens.Black, x, y, size, size);
        }

        private void DrawCurveRubberLines()
        {
            if (activeCurveEditPoints != null
                && activeCurveInsertSegment >= 0
                && activeCurveInsertSegment < activeCurveEditPoints.Count - 1)
            {
                Pos mouse = new Pos(x_Mouse, y_Mouse);
                DrawRubberLine(activeCurveEditPoints[activeCurveInsertSegment], mouse, false);
                DrawRubberLine(mouse, activeCurveEditPoints[activeCurveInsertSegment + 1], false);
                if (activeCurveInsertMidpoint != null)
                    DrawRubberLine(activeCurveInsertMidpoint, mouse, true);
                return;
            }

            if (activeCurveEditPoints != null && activeCurveHandle > 0 && activeCurveHandle < activeCurveEditPoints.Count - 1)
            {
                DrawRubberLine(activeCurveEditPoints[activeCurveHandle - 1], activeCurveEditPoints[activeCurveHandle], false);
                DrawRubberLine(activeCurveEditPoints[activeCurveHandle], activeCurveEditPoints[activeCurveHandle + 1], false);
                return;
            }
        }

        private void DrawRubberLine(Pos p0, Pos p1, bool dashed)
        {
            using Pen pen = new Pen(Color.White, 1.0f);
            if (dashed)
                pen.DashStyle = DashStyle.Dash;
            PointF c0 = ToControlPoint(p0);
            PointF c1 = ToControlPoint(p1);
            controlDC.DrawLine(pen, c0, c1);
        }

        private PointF GetCurveSegmentMidpoint(List<Pos> points, int segmentIndex, PointF fallbackPrevious, PointF fallbackCurrent)
        {
            if (points.Count < 3 || segmentIndex < 0 || segmentIndex >= points.Count - 1)
                return new PointF(
                    (fallbackPrevious.X + fallbackCurrent.X) / 2.0f,
                    (fallbackPrevious.Y + fallbackCurrent.Y) / 2.0f);

            List<Pos> smoothPoints = PerspectiveCorrection.GetSmoothEdgePoints(points);
            const int samplesPerSegment = 12;
            int midpointIndex = Math.Min(smoothPoints.Count - 1, segmentIndex * samplesPerSegment + samplesPerSegment / 2);
            return ToControlPoint(smoothPoints[midpointIndex]);
        }

        private int HitTestBoundaryTiltHandle(Point mousePoint)
        {
            if (topViewEnabled) return -1;
            for (int i = 0; i < 2 && i < Lines.Count; i++)
            {
                Line displayLine = GetDisplayLine(i);
                if (Math.Abs(displayLine.P1.X - displayLine.P0.X) < 1e-6 && Math.Abs(displayLine.P1.Y - displayLine.P0.Y) < 1e-6)
                    continue;
                Pos center = GetBoundaryPivot(i);
                PointF point = ToControlPoint(center);
                int hitRadius = CurveHitRadius;
                if (Math.Abs(mousePoint.X - point.X) <= hitRadius && Math.Abs(mousePoint.Y - point.Y) <= hitRadius)
                    return i;
            }
            return -1;
        }

        private Pos GetBoundaryPivot(int lineIndex)
        {
            Line line = GetDisplayLine(lineIndex);
            return new Pos(
                (line.P0.X + line.P1.X) / 2.0,
                (line.P0.Y + line.P1.Y) / 2.0);
        }

        private bool RotateBoundaryAroundPivot(int boundaryIndex)
        {
            if (boundaryPivot == null || Lines.Count < 4)
                return false;

            return SetBoundaryAngle(boundaryIndex, boundaryPivot, boundaryAngle);
        }

        private bool ResetBoundaryToHorizontal(int boundaryIndex)
        {
            return Math.Abs(Lines[boundaryIndex].P0.Y - Lines[boundaryIndex].P1.Y) > 1e-8
                && SetBoundaryAngle(boundaryIndex, GetBoundaryPivot(boundaryIndex), 0);
        }

        private bool SetBoundaryAngle(int index, Pos pivot, double angle)
        {
            var boundary = new Line
            {
                P0 = pivot,
                P1 = new Pos(pivot.X + Math.Cos(angle), pivot.Y + Math.Sin(angle))
            };
            bool far = index == 0;

            // Intersect the painted cross-section with each end segment. Moving only Y
            // would pull a sloping pavement edge sideways when the boundary is tilted.
            bool Intersect(List<Pos> points, Line edge, out Pos corner)
            {
                if (points.Count < 2)
                    return PerspectiveCorrection.TryGetLineIntersection(boundary, edge, out corner);
                Pos end = far ? points[^1] : points[0];
                Pos adjacent = far ? points[^2] : points[1];
                var segment = new Line { P0 = adjacent, P1 = end };
                return PerspectiveCorrection.TryGetLineIntersection(boundary, segment, out corner)
                    && (corner.X - adjacent.X) * (end.X - adjacent.X)
                     + (corner.Y - adjacent.Y) * (end.Y - adjacent.Y) > 0;
            }

            if (!Intersect(LeftEdgeCurvePoints, Lines[2], out Pos left)
                || !Intersect(RightEdgeCurvePoints, Lines[3], out Pos right)
                || left.X >= right.X)
                return false;

            void SetCorner(List<Pos> points, Line edge, Pos corner)
            {
                var end = new Pos(corner.X, corner.Y);
                if (far) edge.P1 = end;
                else edge.P0 = end;
                if (points.Count >= 2)
                    points[far ? points.Count - 1 : 0] = new Pos(corner.X, corner.Y);
            }

            Lines[index].P0 = left;
            Lines[index].P1 = right;
            SetCorner(LeftEdgeCurvePoints, Lines[2], left);
            SetCorner(RightEdgeCurvePoints, Lines[3], right);
            return true;
        }

        private void DrawBoundaryTiltHandle(int lineIndex)
        {
            if (lineIndex >= Lines.Count)
                return;
            Line line = GetDisplayLine(lineIndex);
            if (Math.Abs(line.P1.X - line.P0.X) < 1e-6 && Math.Abs(line.P1.Y - line.P0.Y) < 1e-6)
                return;
            Pos center = GetBoundaryPivot(lineIndex);
            PointF point = ToControlPoint(center);
            int radius = Math.Max(6, CurveHandleRadius + 2);
            using SolidBrush fill = new SolidBrush(activeBoundaryLine == lineIndex ? Color.Orange : Color.LimeGreen);
            controlDC.FillEllipse(fill, point.X - radius, point.Y - radius, radius * 2, radius * 2);
            controlDC.DrawEllipse(Pens.Black, point.X - radius, point.Y - radius, radius * 2, radius * 2);
        }

        private int HitTestCurveHandle(Point mousePoint, out List<Pos> points, out bool midpoint)
        {
            int handle = HitTestCurveHandle(LeftEdgeCurvePoints, mousePoint, out midpoint);
            if (handle >= 0)
            {
                points = LeftEdgeCurvePoints;
                return handle;
            }

            handle = HitTestCurveHandle(RightEdgeCurvePoints, mousePoint, out midpoint);
            if (handle >= 0)
            {
                points = RightEdgeCurvePoints;
                return handle;
            }

            points = null;
            midpoint = false;
            return -1;
        }

        private int HitTestCurveHandle(List<Pos> points, Point mousePoint, out bool midpoint)
        {
            midpoint = false;
            if (topViewEnabled || points.Count < 2)
                return -1;

            int radius = CurveHitRadius;
            for (int i = 0; i < points.Count; i++)
            {
                PointF point = ToControlPoint(points[i]);
                if (Math.Abs(mousePoint.X - point.X) <= radius && Math.Abs(mousePoint.Y - point.Y) <= radius)
                    return i;
            }

            for (int i = 0; i < points.Count - 1; i++)
            {
                PointF p0 = ToControlPoint(points[i]);
                PointF p1 = ToControlPoint(points[i + 1]);
                PointF midpointPoint = GetCurveSegmentMidpoint(points, i, p0, p1);
                float mx = midpointPoint.X;
                float my = midpointPoint.Y;
                if (Math.Abs(mousePoint.X - mx) <= radius && Math.Abs(mousePoint.Y - my) <= radius)
                {
                    midpoint = true;
                    return i;
                }
            }

            return -1;
        }

        private PointF ToControlPoint(Pos point)
        {
            return new PointF(
                (float)((point.X - x0) * zoom),
                (float)((point.Y - y0) * zoom));
        }

        public void DrawImage(Image image, double X, double Y)
        {
            Rectangle sRect = new Rectangle(0, 0, image.Width, image.Height);
            int dX = (int)((X - x0) * zoom + 0.5);
            int dY = (int)((Y - y0) * zoom + 0.5);
            int dWidth = (int)(image.Width * zoom + 0.5);
            int dHeight = (int)(image.Height * zoom + 0.5);

            Rectangle dRect = new Rectangle(dX, dY, dWidth, dHeight);
            controlDC.DrawImage(image, dRect, sRect, GraphicsUnit.Pixel);
        }

        public void CalcMeasureLength()
        {
            if (measure_ruler != null)
            {
                Pos start = measure_ruler.P0;
                Pos end = measure_ruler.P1;
                measure_ruler = null;
                MeasureAction?.Invoke(start, end);
            }
        }

        private void DrawingArea_Disposed(object sender, EventArgs e)
        {
            // The photo bitmap is owned and disposed by MainForm.
            fastPaintTimer.Dispose();
        }
    }

    public class MouseMoveEventArgs : EventArgs
    {
        public double MouseX = 0.0;
        public double MouseY = 0.0;

        public MouseMoveEventArgs(double X, double Y)
        {
            MouseX = X;
            MouseY = Y;
        }
    }

    public class CommandEventArgs : EventArgs
    {
        public int Command = 0;
        public int SubCommand = 0;
        public double MouseX = 0;
        public double MouseY = 0;
    }

    public class CurveEditEventArgs : EventArgs
    {
        /// <summary>The live point list that was edited (LeftEdgeCurvePoints or RightEdgeCurvePoints).</summary>
        public List<Pos> Points { get; }
        public List<Pos> Before { get; }
        public List<Pos> After { get; }

        public List<Pos> CompanionPoints { get; }
        public List<Pos> CompanionBefore { get; }
        public List<Pos> CompanionAfter { get; }

        public CurveEditEventArgs(
            List<Pos> points, List<Pos> before, List<Pos> after,
            List<Pos> companionPoints = null, List<Pos> companionBefore = null, List<Pos> companionAfter = null)
        {
            Points = points;
            Before = before;
            After = after;
            CompanionPoints = companionPoints;
            CompanionBefore = companionBefore;
            CompanionAfter = companionAfter;
        }
    }

    public class ErrorEditEventArgs : EventArgs
    {
        public SurfaceError Error { get; }
        public SurfaceError Before { get; }
        public SurfaceError After { get; }

        public ErrorEditEventArgs(SurfaceError error, SurfaceError before, SurfaceError after)
        {
            Error = error;
            Before = before;
            After = after;
        }
    }
}
