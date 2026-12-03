using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Windows.Forms;

internal static class Recording
{
    public sealed class FileData { public List<Event> operations { get; set; } }
    public sealed class Event
    {
        public int timing { get; set; }
        public string operationId { get; set; }
        public List<Touch> points { get; set; }
    }
    public sealed class Touch
    {
        public int id { get; set; }
        public int x { get; set; }
        public int y { get; set; }
        public int state { get; set; }
    }

    public static List<LdAction> Import(string path, int limitX, int limitY)
    {
        if (new FileInfo(path).Length > 4 * 1024 * 1024) throw new InvalidDataException("녹화 파일이 4MB를 초과합니다.");
        var source = LdPlan.Codec().Deserialize<FileData>(File.ReadAllText(path));
        if (source == null || source.operations == null || source.operations.Count == 0)
            throw new InvalidDataException("LD 녹화의 operations 목록이 비어 있습니다.");
        var actions = new List<LdAction>();
        Touch down = null;
        int start = 0, passed = 0, previous = 0;
        foreach (var item in source.operations)
        {
            if (item == null || item.timing < previous || item.timing > 3600000 || item.operationId != "PutMultiTouch" ||
                item.points == null || item.points.Count > 1)
                throw new InvalidDataException("가져올 수 있는 녹화는 한 손가락 터치 및 길게 누르기로 구성된 LD 파일입니다.");
            previous = item.timing;
            if (item.points.Count == 0) continue;
            var point = item.points[0];
            if (point == null || point.x < 0 || point.y < 0 || point.x > limitX || point.y > limitY)
                throw new InvalidDataException("녹화 좌표가 지정한 최대 좌표를 벗어납니다.");
            if (point.state == 1 && down == null) { down = point; start = item.timing; continue; }
            if (down == null || down.id != point.id || down.x != point.x || down.y != point.y || point.state < 0 || point.state > 1)
                throw new InvalidDataException("녹화에 드래그 또는 해석할 수 없는 터치가 있습니다. 해당 동작은 편집기에서 직접 추가하세요.");
            if (point.state == 1) continue;
            if (start > passed) actions.Add(new LdAction { Kind = "wait", Value = (start - passed).ToString(CultureInfo.InvariantCulture) });
            string position = String.Format(CultureInfo.InvariantCulture, "{0:F4}, {1:F4}", 100.0 * point.x / limitX, 100.0 * point.y / limitY);
            int duration = item.timing - start;
            if (duration > 60000) throw new InvalidDataException("터치가 60초를 초과합니다.");
            actions.Add(duration < 250 ? new LdAction { Kind = "tap", Value = position } :
                new LdAction { Kind = "swipe", Value = position + ", " + position + ", " + duration.ToString(CultureInfo.InvariantCulture) });
            if (actions.Count > 3000) throw new InvalidDataException("가져올 수 있는 동작은 최대 3000개입니다.");
            passed = duration < 250 ? start : item.timing;
            down = null;
        }
        if (down != null || actions.Count == 0) throw new InvalidDataException("완료된 터치가 없는 녹화입니다.");
        return actions;
    }

    public static List<LdAction> Pick(IWin32Window owner)
    {
        string name;
        return Pick(owner, out name);
    }

    public static List<LdAction> Pick(IWin32Window owner, out string name)
    {
        name = null;
        using (var file = new OpenFileDialog { Filter = "LD 녹화|*.record;*.json|모든 파일|*.*" })
        {
            if (file.ShowDialog(owner) != DialogResult.OK) return null;
            using (var form = new Form { Text = "LD 녹화 좌표 범위", Width = 590, Height = 165, StartPosition = FormStartPosition.CenterParent,
                FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false })
            {
                var x = new NumericUpDown { Minimum = 1, Maximum = 65535, Value = 32767, Width = 70 };
                var y = new NumericUpDown { Minimum = 1, Maximum = 65535, Value = 32767, Width = 70 };
                var accept = new Button { Text = "가져오기", AutoSize = true, DialogResult = DialogResult.OK };
                var body = new FlowLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), FlowDirection = FlowDirection.LeftToRight };
                var note = new Label { Text = "녹화 원본의 최대 좌표를 지정하세요. 가져온 터치 좌표를 확인한 뒤 실행하세요.", AutoSize = true };
                body.Controls.Add(note);
                body.SetFlowBreak(note, true);
                body.Controls.AddRange(new Control[] { new Label { Text = "X 최대", AutoSize = true }, x,
                    new Label { Text = "Y 최대", AutoSize = true }, y, accept });
                form.Controls.Add(body);
                form.AcceptButton = accept;
                if (form.ShowDialog(owner) != DialogResult.OK) return null;
                var actions = Import(file.FileName, (int)x.Value, (int)y.Value);
                name = Path.GetFileName(file.FileName);
                return actions;
            }
        }
    }
}
