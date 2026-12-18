FROM mcr.microsoft.com/playwright:v1.42.0-jammy

# 18/12/2026: lee el importe de las fotos de comprobantes (POST /ocr)
RUN apt-get update && apt-get install -y --no-install-recommends tesseract-ocr tesseract-ocr-spa && rm -rf /var/lib/apt/lists/*

WORKDIR /app

COPY package.json ./
RUN npm install --omit=dev

COPY index.js grupo.js ./

RUN mkdir -p /data/whatsapp-session

ENV NODE_ENV=production
ENV PORT=3001

EXPOSE 3001

CMD ["node", "index.js"]
