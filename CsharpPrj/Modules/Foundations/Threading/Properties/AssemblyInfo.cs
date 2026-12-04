using System.Runtime.CompilerServices;

// 唯一产品发券点位于组合根；测试友元用于构造非法/边界票据。
[assembly: InternalsVisibleTo("FrontEndDriven")]
[assembly: InternalsVisibleTo("Threading.Tests")]
