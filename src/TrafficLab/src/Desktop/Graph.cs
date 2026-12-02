using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace TrafficLab
{
    internal sealed class Graph : Control
    {
        public static readonly Color Ink = Color.FromArgb(225, 234, 244);
        public static readonly Color Muted = Color.FromArgb(151, 169, 189);
        public static readonly Color Surface = Color.FromArgb(27, 40, 57);
        public static readonly Color Border = Color.FromArgb(70, 92, 112);
        public static readonly Color Tcp = Color.FromArgb(99, 195, 255);
        public static readonly Color Udp = Color.FromArgb(237, 173, 100);
        public static readonly Color Mint = Color.FromArgb(83, 220, 177);
        public Topology Model;
        public Session Session;
        public Node CurrentNode;
        public Link CurrentLink;
        public string Protocol = "TCP";
        public bool Locked;
        public event Action Changed;
        public event Action<string> Failed;
        private Node drag, wire;
        private Point offset, cursor;
        private const int W = 138, H = 56;
        private static Rectangle Box(Node n) { return new Rectangle(n.X, n.Y, W, H); }
        private static Point Pin(Node n) { return new Point(n.X + W, n.Y + H / 2); }

        public Graph()
        {
            Size = new Size(970, 638);
            BackColor = Color.FromArgb(17, 25, 38);
            ForeColor = Ink;
            DoubleBuffered = true;
            SetStyle(ControlStyles.ResizeRedraw, true);
            AccessibleName = "通信構成図";
            MouseCaptureChanged += (s,e) => { if (!Capture) { drag = null; wire = null; Invalidate(); } };
        }
        private void NotifyChanged() { Invalidate(); if (Changed != null) Changed(); }
        public void Select(Node node, Link link)
        {
            CurrentNode = node; CurrentLink = link; NotifyChanged();
        }
        public bool IsPin(Node n, Point p)
        {
            var q = Pin(n);
            return !Locked && !Format.Service(n.Kind) && n.Kind != "Scenario" && Math.Abs(q.X - p.X) <= 10 && Math.Abs(q.Y - p.Y) <= 10;
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (Model == null || e.Button != MouseButtons.Left) return;
            var output = Model.Nodes.LastOrDefault(n => IsPin(n, e.Location));
            var node = output ?? Model.Nodes.LastOrDefault(n => Box(n).Contains(e.Location));
            if (node != null)
            {
                Select(node, null);
                if (Locked) return;
                if (output != null) { wire = node; cursor = e.Location; }
                else { drag = node; offset = new Point(e.X - node.X, e.Y - node.Y); }
                Capture = true;
            }
            else
            {
                Link hit = null;
                foreach (var l in Model.Links.AsEnumerable().Reverse())
                    using (var path = Wire(l))
                    using (var area = new Pen(Color.White, 14))
                        if (path.IsOutlineVisible(e.Location, area)) { hit = l; break; }
                Select(null, hit);
            }
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (drag != null)
            {
                drag.X = Math.Max(0, Math.Min(822, e.X - offset.X));
                drag.Y = Math.Max(0, Math.Min(572, e.Y - offset.Y));
                Invalidate();
            }
            else if (wire != null) { cursor = e.Location; Invalidate(); }
            else if (Model != null)
                Cursor = Model.Nodes.Any(n => IsPin(n, e.Location)) ? Cursors.Cross :
                    (!Locked && Model.Nodes.Any(n => Box(n).Contains(e.Location))) ? Cursors.SizeAll : Cursors.Default;
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            var source = wire;
            wire = null; drag = null;
            Capture = false;
            if (source != null)
            {
                var target = Model.Nodes.LastOrDefault(n => n != source && Box(n).Contains(e.Location));
                if (target != null)
                {
                    try { Select(null, Model.AddLink(source.Id, target.Id, Protocol)); }
                    catch (InvalidOperationException ex) { if (Failed != null) Failed(ex.Message); }
                }
            }
            Invalidate();
        }

        private GraphicsPath Wire(Link link) { PointF a, b, middle; return Wire(link, out a, out b, out middle); }
        private GraphicsPath Wire(Link link, out PointF a, out PointF b, out PointF pos)
        {
            var src = Model.Nodes.Find(n => n.Id == link.From);
            var dst = Model.Nodes.Find(n => n.Id == link.To);
            PointF c = new PointF(src.X + W / 2f, src.Y + H / 2f);
            PointF d = new PointF(dst.X + W / 2f, dst.Y + H / 2f);
            float dx = d.X - c.X, dy = d.Y - c.Y;
            if (dx == 0 && dy == 0) dx = link.From < link.To ? 1 : -1;
            var group = Model.Links.Where(l => (l.From == link.From && l.To == link.To) ||
                (l.To == link.From && l.From == link.To)).OrderBy(l => l.From).ThenBy(l => l.Protocol).ToList();
            float lane = (group.IndexOf(link) - (group.Count - 1) / 2f) * 30f * (link.From < link.To ? 1 : -1);
            float len = (float)Math.Sqrt(dx * dx + dy * dy);
            float ux = dx / len, uy = dy / len;
            float distance = Math.Min(W / 2f / Math.Max(0.001f, Math.Abs(ux)), H / 2f / Math.Max(0.001f, Math.Abs(uy)));
            a = new PointF(c.X + ux * distance, c.Y + uy * distance);
            b = new PointF(d.X - ux * distance, d.Y - uy * distance);
            PointF p = new PointF(a.X * .70f + b.X * .30f - uy * lane, a.Y * .70f + b.Y * .30f + ux * lane);
            PointF q = new PointF(a.X * .30f + b.X * .70f - uy * lane, a.Y * .30f + b.Y * .70f + ux * lane);
            pos = new PointF((a.X + b.X + 3 * p.X + 3 * q.X) / 8, (a.Y + b.Y + 3 * p.Y + 3 * q.Y) / 8);
            var result = new GraphicsPath();
            result.AddBezier(a, p, q, b);
            return result;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var grid = new SolidBrush(Color.FromArgb(37, 50, 66)))
                for (int x = 16; x < Width; x += 20)
                    for (int y = 20; y < Height; y += 20)
                        if (e.ClipRectangle.Contains(x,y)) g.FillEllipse(grid, x, y, 2, 2);
            if (Model == null) return;
            foreach (var link in Model.Links)
            {
                PointF a, b, m;
                Color color = link.Protocol == "TCP" ? Tcp : link.Protocol == "SNMP" ? Mint :
                    link.Protocol == "NTP" ? Color.FromArgb(199, 163, 250) : Udp;
                Peer p;
                if (Session != null && Session.Peers.TryGetValue(link.From, out p) && (p.Paused || !p.Alive))
                    color = Muted;
                using (var path = Wire(link, out a, out b, out m))
                using (var pen = new Pen(color, link == CurrentLink ? 4 : 2))
                using (var cap = new AdjustableArrowCap(4, 5, true))
                {
                    pen.CustomEndCap = cap;
                    g.DrawPath(pen, path);
                }
                var tag = new Rectangle((int)m.X - 19, (int)m.Y - 9, 38, 18);
                using (var bg = new SolidBrush(BackColor)) g.FillRectangle(bg, tag);
                TextRenderer.DrawText(g, link.Protocol, Font, tag, color, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
            foreach (var node in Model.Nodes)
            {
                var rect = Box(node);
                Peer p = null;
                if (Session != null) Session.Peers.TryGetValue(node.Id, out p);
                bool alive = p != null && p.Alive;
                Color accent = !alive ? Muted : p.Paused ? Udp : Mint;
                using (var fill = new SolidBrush(Surface)) g.FillRectangle(fill, rect);
                using (var pen = new Pen(node == CurrentNode ? Tcp : Border, node == CurrentNode ? 2 : 1))
                    g.DrawRectangle(pen, rect);
                TextRenderer.DrawText(g, node.Name, Font, new Rectangle(rect.X + 10, rect.Y + 6, W - 19, 22), Ink,
                    TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                string subtitle = node.Kind == "External" ? "実アプリ / 管理外" :
                    alive ? (Format.Service(node.Kind) ? node.Kind + " :" + p.UdpPort : "PID " + p.Process.Id) + (p.Paused ? " 停止中" : "") :
                    Format.Service(node.Kind) ? node.Kind + (node.Port == 0 ? " / 自動" : " :" + node.Port) :
                    node.Port == 0 ? "127.0.0.1  自動" : "127.0.0.1:" + node.Port;
                TextRenderer.DrawText(g, subtitle, Font, new Rectangle(rect.X + 10, rect.Y + 29, W - 18, 20), accent,
                    TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter);
                if (!Locked && !Format.Service(node.Kind) && node.Kind != "Scenario")
                    using (var fill = new SolidBrush(Tcp)) { var q = Pin(node); g.FillEllipse(fill, q.X - 5, q.Y - 5, 10, 10); }
            }
            if (wire != null)
                using (var pen = new Pen(Tcp, 2) { DashStyle = DashStyle.Dot }) g.DrawLine(pen, Pin(wire), cursor);
            if (Model.Nodes.Count == 0)
                TextRenderer.DrawText(g, "「＋ ノード」からプロセスを追加", Font, ClientRectangle, Muted,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
    }
}
