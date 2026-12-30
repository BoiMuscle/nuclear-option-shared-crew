using System;

namespace UnityEngine
{
    public class Object
    {
        public int GetInstanceID() => throw null;
        public static void Destroy(Object value) => throw null;
        public static implicit operator bool(Object value) => throw null;
        public static bool operator ==(Object left, Object right) => throw null;
        public static bool operator !=(Object left, Object right) => throw null;
    }
    public class Component : Object
    {
        public GameObject gameObject => throw null;
        public Transform transform => throw null;
    }
    public class Behaviour : Component { public bool enabled { get; set; } }
    public class MonoBehaviour : Behaviour {}
    public class ScriptableObject : Object {}
    public class Camera : Behaviour
    {
        public Vector3 WorldToScreenPoint(Vector3 point) => throw null;
    }
    public class GameObject : Object
    {
        public GameObject(string name) { throw null; }
        public Transform transform => throw null;
    }
    public class Transform : Component
    {
        public Vector3 position { get; set; }
        public Quaternion rotation { get; set; }
        public Transform parent => throw null;
        public Vector3 forward => throw null;
        public void SetParent(Transform parent, bool worldPositionStays) => throw null;
        public Vector3 TransformPoint(Vector3 position) => throw null;
        public Vector3 InverseTransformPoint(Vector3 position) => throw null;
        public bool IsChildOf(Transform parent) => throw null;
    }
    public enum KeyCode { F8 = 289 }
    public struct Rect
    {
        public Rect(float x, float y, float width, float height) { throw null; }
        public float x { get; set; }
        public float y { get; set; }
        public float width { get; set; }
        public float height => throw null;
    }
    public struct Vector2 {}
    public struct Vector3
    {
        public float x, y, z;
        public Vector3(float x, float y, float z) { throw null; }
        public static Vector3 zero => throw null;
        public Vector3 normalized => throw null;
        public float magnitude => throw null;
        public float sqrMagnitude => throw null;
        public static float Dot(Vector3 left, Vector3 right) => throw null;
        public static Vector3 operator -(Vector3 left, Vector3 right) => throw null;
        public static bool operator ==(Vector3 left, Vector3 right) => throw null;
        public static bool operator !=(Vector3 left, Vector3 right) => throw null;
    }
    public struct Quaternion
    {
        public static Quaternion Inverse(Quaternion rotation) => throw null;
        public static Quaternion operator *(Quaternion left, Quaternion right) => throw null;
    }
    public struct Mathf
    {
        public static float Clamp(float value, float min, float max) => throw null;
        public static int Min(int left, int right) => throw null;
        public static float Min(float left, float right) => throw null;
        public static float Max(float left, float right) => throw null;
    }
    public class Screen
    {
        public static int width => throw null;
        public static int height => throw null;
    }
    public class Application { public static bool isFocused => throw null; }
    public class Time
    {
        public static float realtimeSinceStartup => throw null;
        public static float unscaledTime => throw null;
        public static int frameCount => throw null;
    }
}
