namespace DoubleShoter.Models
{
    public class Category
    {
        public int Id { get; set; }
        public string NameAr { get; set; } = string.Empty;
        public string Icon { get; set; } = string.Empty;
        public bool IsArchived { get; set; }
        public string? ImagePath { get; set; }

        public string? AbsoluteImagePath
        {
            get
            {
                if (string.IsNullOrWhiteSpace(ImagePath)) return null;
                if (ImagePath.StartsWith("http://", System.StringComparison.OrdinalIgnoreCase) || 
                    ImagePath.StartsWith("https://", System.StringComparison.OrdinalIgnoreCase) ||
                    ImagePath.StartsWith("pack://", System.StringComparison.OrdinalIgnoreCase))
                    return ImagePath;

                string? resolved = DoubleShoter.Helpers.ImageCacheHelper.ResolveLocalFilePath(ImagePath);
                if (resolved != null) return resolved;

                if (System.IO.Path.IsPathRooted(ImagePath)) return ImagePath;
                return System.IO.Path.Combine(DoubleShoter.Helpers.AppPaths.AppDataFolder, ImagePath);
            }
        }
    }
}
