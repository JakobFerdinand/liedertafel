const maxEdge = 2000;
const keepBelow = 1.5 * 1024 * 1024;

/** Verkleinert große Handyfotos im Browser, bevor sie ins Repository wandern. GIFs bleiben unverändert. */
export async function shrinkImage(file: File): Promise<File> {
	if (!/^image\/(jpeg|png|webp)$/.test(file.type)) return file;
	let bitmap: ImageBitmap;
	try {
		bitmap = await createImageBitmap(file, { imageOrientation: "from-image" });
	} catch {
		return file;
	}
	const scale = Math.min(1, maxEdge / Math.max(bitmap.width, bitmap.height));
	if (scale === 1 && file.size <= keepBelow) return file;
	const canvas = document.createElement("canvas");
	canvas.width = Math.round(bitmap.width * scale);
	canvas.height = Math.round(bitmap.height * scale);
	const context = canvas.getContext("2d");
	if (!context) return file;
	const type = file.type === "image/png" ? "image/png" : "image/jpeg";
	if (type === "image/jpeg") {
		context.fillStyle = "#fff";
		context.fillRect(0, 0, canvas.width, canvas.height);
	}
	context.drawImage(bitmap, 0, 0, canvas.width, canvas.height);
	bitmap.close();
	const blob = await new Promise<Blob | null>((resolve) => canvas.toBlob(resolve, type, 0.85));
	if (!blob || (scale === 1 && blob.size >= file.size)) return file;
	const extension = type === "image/png" ? ".png" : ".jpg";
	return new File([blob], file.name.replace(/(\.[^.]*)?$/, extension), { type });
}
