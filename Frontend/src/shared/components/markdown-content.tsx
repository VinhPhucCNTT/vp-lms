import Markdown from "react-markdown";

function safeLink(url: string): string | undefined {
  try {
    const { protocol } = new URL(url, "https://example.invalid");
    if (protocol === "https:" || protocol === "http:") return url;
  } catch {
    // Invalid URLs render without an href.
  }
  return undefined;
}

export function MarkdownContent({ markdown, omitLeadingHeading }: { markdown: string; omitLeadingHeading?: string }) {
  const firstContentOffset = omitLeadingHeading ? markdown.length - markdown.trimStart().length : 0;
  return (
    <div className="min-w-0 space-y-4 text-sm leading-relaxed wrap-break-word
      [&_:is(h1,h2,h3,h4,h5,h6)]:font-semibold [&_h1]:text-xl [&_h2]:text-lg [&_h3]:text-base
      [&_ul]:list-disc [&_ol]:list-decimal [&_:is(ul,ol)]:ps-6 [&_li+li]:mt-1
      [&_blockquote]:border-s-2 [&_blockquote]:ps-4
      [&_a[href]]:text-primary [&_a[href]]:underline [&_a[href]]:underline-offset-2
      [&_code]:rounded [&_code]:bg-muted [&_code]:px-1
      [&_pre]:overflow-x-auto [&_pre]:rounded-md [&_pre]:bg-muted [&_pre]:p-3 [&_pre_code]:p-0">
      <Markdown skipHtml disallowedElements={["img"]} urlTransform={safeLink}
        allowElement={omitLeadingHeading ? (element, _index, parent) => {
          if (parent?.type !== "root" || !/^h[1-6]$/.test(element.tagName) ||
              element.position?.start.offset !== firstContentOffset) return true;
          if (element.children.some((child) => child.type !== "text")) return true;
          const heading = element.children.map((child) => child.type === "text" ? child.value : "").join("");
          return heading.trim() !== omitLeadingHeading.trim();
        } : undefined}>
        {markdown}
      </Markdown>
    </div>
  );
}
