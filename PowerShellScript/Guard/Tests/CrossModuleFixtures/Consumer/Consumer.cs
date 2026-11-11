namespace Fixture.Consumer
{
    // 跨模块引用：必须触发 REFUSE(exit 1)
    public class Uses
    {
        private LoopStateProbe _probe;
    }
}
