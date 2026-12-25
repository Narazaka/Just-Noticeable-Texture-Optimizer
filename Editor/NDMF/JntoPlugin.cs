using nadena.dev.ndmf;
using nadena.dev.ndmf.animator;
using Narazaka.VRChat.Jnto.Editor;
using Narazaka.VRChat.Jnto.Editor.Preview;

[assembly: ExportsPlugin(typeof(JntoPlugin))]

namespace Narazaka.VRChat.Jnto.Editor
{
    public class JntoPlugin : Plugin<JntoPlugin>
    {
        public override string QualifiedName => "net.narazaka.vrchat.jnto";
        public override string DisplayName => "Just-Noticeable Texture Optimizer";

        protected override void Configure()
        {
            InPhase(BuildPhase.Optimizing)
                .AfterPlugin("net.rs64.tex-trans-tool")
                .BeforePlugin("com.anatawa12.avatar-optimizer")
                .WithRequiredExtension(typeof(AnimatorServicesContext), s => s
                    .Run(TextureShrinkPass.Instance)
                    .PreviewingWith(new TextureOptimizerPreviewFilter()));
        }
    }
}
