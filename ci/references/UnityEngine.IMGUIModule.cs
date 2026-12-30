namespace UnityEngine
{
    public class GUI
    {
        public delegate void WindowFunction(int id);
        public static void Box(Rect position, string text) => throw null;
        public static void Label(Rect position, string text) => throw null;
        public static void DragWindow(Rect area) => throw null;
    }
    public class GUILayoutOption {}
    public class GUILayout
    {
        public static GUILayoutOption ExpandHeight(bool expand) => throw null;
        public static GUILayoutOption Height(float height) => throw null;
        public static GUILayoutOption MaxHeight(float height) => throw null;
        public static GUILayoutOption Width(float width) => throw null;
        public static Rect Window(int id, Rect rect, GUI.WindowFunction callback, string title, params GUILayoutOption[] options) => throw null;
        public static void Label(string text, params GUILayoutOption[] options) => throw null;
        public static bool Button(string text, params GUILayoutOption[] options) => throw null;
        public static void BeginHorizontal(params GUILayoutOption[] options) => throw null;
        public static void EndHorizontal() => throw null;
        public static void Space(float amount) => throw null;
        public static Vector2 BeginScrollView(Vector2 position, params GUILayoutOption[] options) => throw null;
        public static void EndScrollView() => throw null;
    }
}
