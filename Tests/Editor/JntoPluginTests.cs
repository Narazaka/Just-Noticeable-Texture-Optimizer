using NUnit.Framework;
using Narazaka.VRChat.Jnto.Editor;

public class JntoPluginTests
{
    [Test]
    public void Plugin_QualifiedName_Stable() => Assert.AreEqual("net.narazaka.vrchat.jnto", new JntoPlugin().QualifiedName);
}
