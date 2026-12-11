namespace Turian.Tests;

/// <summary>Writing a member through the inspector: fields, writable properties and what it refuses.</summary>
public sealed class MemberValueAccessorSetTests
{
    sealed class Target
    {
        public int Field = -1;

        public int Writable { get; set; }

        public int ReadOnly { get; } = 4;

        public int Throwing
        {
            get => 0;
            set => throw new InvalidOperationException("rejected");
        }

        public int Method() => 0;

        public string? Label { get; set; }
    }

    static Target Create() => new();

    static MemberInfo Member(string name) => typeof(Target).GetMember(name)[0];

    /// <summary>Fields and writable properties take the value and report the mutation.</summary>
    [Fact]
    public void WritesFieldsAndWritableProperties()
    {
        var target = Create();
        var mutated = new List<object>();

        Member(nameof(Target.Field)).SetValue(target, 5, mutated.Add);
        Member(nameof(Target.Writable)).SetValue(target, 6, mutated.Add);

        Assert.Equal(5, target.Field);
        Assert.Equal(6, target.Writable);
        Assert.Equal(2, mutated.Count);
        Assert.All(mutated, notified => Assert.Same(target, notified));
    }

    /// <summary>A read-only property and a setter that throws leave the target untouched and report nothing.</summary>
    [Fact]
    public void IgnoresReadOnlyAndThrowingSetters()
    {
        var target = Create();
        var mutated = new List<object>();

        Member(nameof(Target.ReadOnly)).SetValue(target, 9, mutated.Add);
        Member(nameof(Target.Throwing)).SetValue(target, 9, mutated.Add);

        Assert.Equal(4, target.ReadOnly);
        Assert.Empty(mutated);
    }

    /// <summary>A write that changes nothing reports false, and a changed value reports true and notifies once.</summary>
    [Fact]
    public void TrySetValueWritesOnlyChangedValues()
    {
        var target = Create();
        var mutated = new List<object>();

        Assert.True(MemberValueAccessor.TrySetValue(Member(nameof(Target.Field)), target, 5, mutated.Add));
        Assert.False(MemberValueAccessor.TrySetValue(Member(nameof(Target.Field)), target, 5, mutated.Add));

        Assert.Equal(5, target.Field);
        Assert.Single(mutated);
    }

    /// <summary>Clearing a value that is not a reference is refused without touching the target.</summary>
    [Fact]
    public void TrySetValueRefusesNullForNonReferences()
    {
        var target = Create();
        target.Label = "kept";

        Assert.False(MemberValueAccessor.TrySetValue(Member(nameof(Target.Label)), target, null));
        Assert.Equal("kept", target.Label);
    }

    /// <summary>Only fields and properties can be written; a method is refused.</summary>
    [Fact]
    public void RejectsMethods()
    {
        var error = Assert.Throws<ArgumentException>(static () => Member(nameof(Target.Method)).SetValue(Create(), 1));

        Assert.Equal("member", error.ParamName);
    }
}
